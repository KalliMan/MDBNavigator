using MDBNavigator.API.Tests.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // A guest of the public demo may not write. FerretDB has no users who may only read, so this refusal is all there is between a guest and
    // the data: every writing command, and every way to hide one. There is one way to run a text (POST /api/databaseCommand): the whole
    // editor, a part of it and a saved query all take it, with the text they want to run.
    public abstract class MongoGuestWriteTests
    {
        internal static readonly string[] Writes =
        [
            "db.kept.insertOne({ a: 1 })",
            "db.kept.insertMany([{ a: 1 }])",
            "db.kept.updateOne({}, { $set: { a: 1 } })",
            "db.kept.updateMany({}, { $set: { a: 1 } })",
            "db.kept.replaceOne({}, { a: 1 })",
            "db.kept.deleteOne({})",
            "db.kept.deleteMany({})",
            "db.kept.findOneAndUpdate({}, { $set: { a: 1 } })",
            "db.kept.findOneAndReplace({}, { a: 1 })",
            "db.kept.findOneAndDelete({})",
            "db.kept.createIndex({ a: 1 })",
            "db.kept.dropIndex('_id_')",
            "db.kept.drop()",
            "db.kept.renameCollection('taken')",
            "db.createCollection('made')",
            "db.createView('made', 'kept', [])",
            "db.kept.aggregate([{ $out: 'made' }])",
            "db.kept.aggregate([{ $merge: 'made' }])",
            // As stages of their own, in another database, with the name written otherwise, and next to another stage.
            "db.kept.aggregate({ $match: {} }, { $out: { db: 'smoke', coll: 'made' } })",
            "db.kept.aggregate([{ '\\x24out': 'made' }])",
            "db.kept.aggregate([{ $match: {}, $out: 'made' }])",
            // Deep in another stage.
            "db.kept.aggregate([{ $lookup: { from: 'kept', pipeline: [{ $out: 'made' }], as: 'x' } }])",
            "db.kept.aggregate([{ $facet: { a: [{ $merge: { into: 'made' } }] } }])",
            "db.kept.aggregate([{ $unionWith: { coll: 'kept', pipeline: [{ $facet: { a: [{ $out: 'made' }] } }] } }])",
            // Explained: FerretDB would empty the collection.
            "db.kept.aggregate([{ $out: 'kept' }]).explain()",
            "db.kept.aggregate([{ $merge: 'made' }]).explain('executionStats')",
            // After commands that read, and in the shadow of a comment.
            "db.kept.find();\ndb.kept.countDocuments();\ndb.kept.drop()",
            "db.kept.find() // only reading\n/* really */ db['kept'].deleteMany({})"
        ];

        private const string MayOnlyRead = "this connection may only read. Nothing was run.";

        private readonly MongoServerFixture _fixture;

        protected MongoGuestWriteTests(MongoServerFixture fixture) => _fixture = fixture;

        private async Task<QueryRun> RunAsync(ApiSession session, string connectionId, string text, string database, HubListener hub)
        {
            var executionId = Guid.NewGuid().ToString();
            await MongoServerFixture.PostExecuteAsync(session, connectionId, text, executionId, database).ShouldBeAsync(HttpStatusCode.Accepted);
            var finished = await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(30));
            return new QueryRun(executionId, hub.Statements(executionId), hub.Batches(executionId), finished, hub.StatementResults(executionId), hub.Notices(executionId), hub.Arrival(executionId));
        }

        // The documents, the indexes and the names of all collections.
        private static async Task<string> StateAsync(IMongoDatabase database)
        {
            var names = await (await database.ListCollectionNamesAsync()).ToListAsync();
            var kept = database.GetCollection<BsonDocument>("kept");
            var documents = await kept.Find(new BsonDocument()).ToListAsync();
            var indexes = await (await kept.Indexes.ListAsync()).ToListAsync();
            return $"{string.Join(',', names.Order())} {documents.ToJson()} {string.Join(',', indexes.Select(index => index["name"]))}";
        }

        [Fact]
        public async Task Every_write_of_a_guest_is_refused_counted_and_never_sent()
        {
            using var client = _fixture.Client();
            var name = $"guest_{Guid.NewGuid():N}";
            var database = client.GetDatabase(name);
            await database.GetCollection<BsonDocument>("kept").InsertOneAsync(new BsonDocument { { "_id", 1 }, { "text", "as it was" } });
            var before = await StateAsync(database);
            using var guest = await _fixture.Demo.NewGuestAsync();
            var connectionId = await _fixture.ConnectAsync(guest);
            await using var hub = await guest.ListenAsync(webSocket: true);

            // Reading is what a guest is here for, and costs nothing.
            Assert.Equal("Completed", (await RunAsync(guest, connectionId, "db.kept.find()", name, hub)).Finished.GetProperty("status").GetString());
            for (var i = 0; i < Writes.Length; i++)
            {
                var run = await RunAsync(guest, connectionId, Writes[i], name, hub);

                var error = run.Finished.GetProperty("error").GetString() ?? "";
                Assert.True(run.Finished.GetProperty("status").GetString() == "Failed" && error.Contains(MayOnlyRead), $"{Writes[i]}: {error}");
                Assert.True(run.Batches.Count == 0 && run.StatementResults!.Count == 0, $"{Writes[i]}: something ran");
                Assert.Equal(i == Writes.Length - 1, error.EndsWith("This session has ended after too many refused actions."));
            }

            await guest.Client.GetAsync("/api/auth/me").ShouldBeAsync(HttpStatusCode.Unauthorized);
            Assert.Equal(before, await StateAsync(database));
            await client.DropDatabaseAsync(name);
        }

        // The connection keeps it, however it was opened.
        [Fact]
        public async Task A_connection_opened_again_may_still_only_read()
        {
            using var guest = await _fixture.Demo.NewGuestAsync();
            var connectionId = await _fixture.ConnectAsync(guest);
            await guest.Client.PostAsync($"/api/databaseConnection/disconnect/{connectionId}", null).ShouldBeAsync(HttpStatusCode.OK);
            await guest.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", _fixture.ConnectBody()).ShouldBeAsync(HttpStatusCode.OK);
            await using var hub = await guest.ListenAsync();

            var run = await RunAsync(guest, connectionId, "db.made.insertOne({})", $"guest_{Guid.NewGuid():N}", hub);

            Assert.Contains(MayOnlyRead, run.Finished.GetProperty("error").GetString());
        }

        // It is the guest, not the demo.
        [Fact]
        public async Task An_account_in_the_same_app_may_write()
        {
            using var client = _fixture.Client();
            var name = $"guest_{Guid.NewGuid():N}";
            using var admin = await _fixture.Demo.SignInAsAdminAsync();
            var connectionId = await _fixture.ConnectAsync(admin);
            await using var hub = await admin.ListenAsync();

            var run = await RunAsync(admin, connectionId, "db.made.insertOne({})", name, hub);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            await client.DropDatabaseAsync(name);
        }
    }

    [Collection(MongoCollection.Name)]
    public sealed class MongoGuestWriteTestsOnMongoDb(MongoAppFixture fixture) : MongoGuestWriteTests(fixture);

    [Collection(FerretDbCollection.Name)]
    public sealed class MongoGuestWriteTestsOnFerretDb(FerretDbAppFixture fixture) : MongoGuestWriteTests(fixture);
}
