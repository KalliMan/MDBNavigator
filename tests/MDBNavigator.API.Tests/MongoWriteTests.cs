using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.MongoDb;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Writing with commands on MongoDB and FerretDB. Written once, run against both servers; each test has a database of its own.
    public abstract class MongoWriteTests : IAsyncLifetime
    {
        // Some milliseconds for each document, so that a stop comes in the middle.
        private const string SlowUpdate = "db.many.updateMany({}, [{ $set: { s: { $reduce: { input: { $range: [0, 20000] }, initialValue: 0, in: { $add: ['$$value', '$$this'] } } } } }])";

        private protected readonly MongoServerFixture Fixture;
        private readonly MongoClient _client;

        protected MongoWriteTests(MongoServerFixture fixture)
        {
            Fixture = fixture;
            _client = fixture.Client();
            Name = $"write_{Guid.NewGuid():N}";
        }

        private protected string Name { get; }

        private protected IMongoDatabase Database => _client.GetDatabase(Name);

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            await _client.DropDatabaseAsync(Name);
            _client.Dispose();
        }

        private protected static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private protected static string Error(QueryRun run) => run.Finished.GetProperty("error").GetString() ?? "";

        // "column=value, …" of the one row of a statement; "" for none.
        private protected static string Row(QueryRun run, int statement = 0)
        {
            var batch = run.Batches.Single(batch => batch.GetProperty("statementIndex").GetInt32() == statement);
            var columns = batch.GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("fieldName").GetString());
            return batch.GetProperty("rows").GetArrayLength() == 0 ? "" : string.Join(", ", columns.Zip(batch.GetProperty("rows")[0].EnumerateArray(), (column, value) => $"{column}={value.GetRawText()}"));
        }

        private protected static int Affected(QueryRun run, int statement = 0) => run.StatementResults![statement].GetProperty("recordsAffected").GetInt32();

        // "name change", as the browser gets it.
        private protected static string[] Changed(QueryRun run) => run.Finished.GetProperty("changedObjects") is { ValueKind: JsonValueKind.Array } list
            ? [.. list.EnumerateArray().Select(changed => $"{changed.GetProperty("name").GetString()} {changed.GetProperty("change").GetString()}").Order()] : [];

        private protected Task<QueryRun> RunAsync(string text, AppFixture? app = null) => Fixture.RunAsync(text, Name, app);

        private protected async Task<QueryRun> CompletedAsync(string text)
        {
            var run = await RunAsync(text);
            Assert.True(Status(run) == "Completed", Error(run));
            return run;
        }

        private protected async Task<string> DocumentsAsync(string collection, string filter = "{}")
            => string.Join(' ', (await Database.GetCollection<BsonDocument>(collection).Find(BsonDocument.Parse(filter)).Sort("{ _id: 1 }").ToListAsync()).Select(document => document.ToJson()));

        private protected async Task<string[]> CollectionsAsync() => [.. (await (await Database.ListCollectionNamesAsync()).ToListAsync()).Order()];

        // By the words of the servers of today. When one fails after an update of a server, its words have changed: see MongoErrorHints.
        [Theory]
        [InlineData("db.films.aggregate([{ $mach: {} }])", "Did you mean $match?")]
        [InlineData("db.films.find({ year: { $gtr: 1 } })", "Did you mean $gt?")]
        [InlineData("db.films.find({ $match: { year: 1 } })", "$match is a stage of a pipeline: db.films.aggregate([{ $match: … }]).")]
        [InlineData("db.films.aggregate([{ $project: { y: { $divid: [1, 2] } } }])", "Did you mean $divide?")]
        [InlineData("db.films.aggregate([{ $group: { _id: null, c: { $summ: 1 } } }])", "Did you mean $sum?")]
        [InlineData("db.films.updateMany({}, { $sett: { a: 1 } })", "Did you mean $set?")]
        [InlineData("db.films.find().hint('nope')", MongoErrorHints.NoSuchIndex)]
        [InlineData("db.films.find({ place: { $near: [1, 2] } })", MongoErrorHints.NoPlaceIndex)]
        [InlineData("db.films.find({ $text: { $search: 'x' } })", MongoErrorHints.NoTextIndex)]
        [InlineData("db.nothing.getIndexes()", MongoErrorHints.NoSuchCollection)]
        [InlineData("db.films.aggregate([{ $match: { year: 1979 } }, { $geoNear: { near: { type: 'Point', coordinates: [1, 2] }, distanceField: 'd' } }])", MongoErrorHints.NotFirstPlaceStage)]
        [InlineData("db.films.aggregate([{ $geoNear: { near: { type: 'Point', coordinates: [1, 2] }, distanceField: 'd' } }])", MongoErrorHints.NoPlaceIndex)]
        public async Task An_error_of_the_server_comes_with_a_hint(string command, string hint)
        {
            await CompletedAsync("db.films.insertMany([{ year: 1979 }, { year: 1979 }])");

            var run = await RunAsync(command);

            Assert.Equal("Failed", Status(run));
            Assert.EndsWith($"\nHINT: {hint}", Error(run));
            Assert.DoesNotContain("caused by", Error(run));
            Assert.DoesNotContain("stays changed", Error(run));
        }

        // The hint has the command that lists them, for the keys of the index. The user copies it into the editor.
        [Theory]
        [InlineData("{ year: 1 }", "_id=1979, count=2")]
        // A document without a field, and one with null in it, are the same to an index.
        [InlineData("{ 'person.name': 1, age: 1 }", "_id=\"{\\\"person_name\\\": null, \\\"age\\\": null}\", count=3")]
        public async Task The_duplicates_in_the_way_of_a_unique_index_can_be_listed(string keys, string expected)
        {
            await CompletedAsync("db.films.insertMany([{ year: 1979 }, { year: 1979, age: null }, { year: 1986, person: { name: null } }])");

            var error = Error(await RunAsync($"db.films.createIndex({keys}, {{ unique: true }})"));

            Assert.Contains($"\nHINT: {MongoErrorHints.DuplicatesInTheWay} ", error);
            var run = await CompletedAsync(error[error.IndexOf("db.films.aggregate(", StringComparison.Ordinal)..]);
            Assert.Equal(expected, Row(run));
        }

        // For both servers a collection that isn't there is an empty one.
        [Fact]
        public async Task A_command_that_finds_nothing_says_when_there_is_no_such_collection()
        {
            var run = await CompletedAsync("db.films.find(); db.films.insertOne({ year: 1979 }); db.films.find({ year: 5 }); db.Films.count(); db.films.find()");

            Assert.Equal([MongoQueryRunner.NoSuchCollection("films"), MongoQueryRunner.NoSuchCollection("Films")], run.Notices!.Select(notice => notice.GetProperty("message").GetString()!));
        }

        [Fact]
        public async Task Inserting()
        {
            var run = await CompletedAsync("db.films.insertOne({ title: 'Alien' }); db.films.insertOne({ _id: 5 }); db.films.insertMany([{ _id: 6 }, { _id: 7, a: [1] }])");

            Assert.Matches("^insertedId=\"[0-9a-f]{24}\"$", Row(run));
            Assert.Equal("insertedId=5", Row(run, 1));
            Assert.Equal("insertedCount=2, insertedIds=\"[6, 7]\"", Row(run, 2));
            Assert.Equal((1, 1, 2, 4), (Affected(run), Affected(run, 1), Affected(run, 2), run.Finished.GetProperty("recordsAffected").GetInt32()));
            // It may not have been there.
            Assert.Equal(["films Contents"], Changed(run));
            Assert.Equal(4, await Database.GetCollection<BsonDocument>("films").CountDocumentsAsync("{}"));
        }

        [Fact]
        public async Task Updating()
        {
            await CompletedAsync("db.films.insertMany([{ _id: 1, y: 1 }, { _id: 2, y: 1 }, { _id: 3, y: 2, l: [{ k: 1 }, { k: 2 }] }])");

            var run = await CompletedAsync("""
                db.films.updateOne({ y: 1 }, { $set: { a: 1 } });
                db.films.updateMany({ y: 1 }, { $set: { a: 1 } });
                db.films.updateMany({ y: 9 }, { $set: { a: 1 } });
                db.films.updateOne({ _id: 4 }, { $set: { a: 1 } }, { upsert: true });
                db.films.updateMany({ _id: 3 }, { $set: { 'l.$[x].k': 5 } }, { arrayFilters: [{ 'x.k': 1 }] });
                db.films.updateOne({ _id: 1 }, [{ $set: { b: '$y' } }]);
                db.films.replaceOne({ _id: 2 }, { c: 3 })
                """);

            Assert.Equal(["matchedCount=1, modifiedCount=1", "matchedCount=2, modifiedCount=1", "matchedCount=0, modifiedCount=0", "matchedCount=0, modifiedCount=0, upsertedId=4",
                "matchedCount=1, modifiedCount=1", "matchedCount=1, modifiedCount=1", "matchedCount=1, modifiedCount=1"], Enumerable.Range(0, 7).Select(i => Row(run, i)));
            Assert.Equal([1, 1, 0, 1, 1, 1, 1], Enumerable.Range(0, 7).Select(i => Affected(run, i)));
            Assert.Equal("{ \"_id\" : 1, \"y\" : 1, \"a\" : 1, \"b\" : 1 } { \"_id\" : 2, \"c\" : 3 } { \"_id\" : 3, \"y\" : 2, \"l\" : [{ \"k\" : 5 }, { \"k\" : 2 }] } { \"_id\" : 4, \"a\" : 1 }", await DocumentsAsync("films"));
        }

        [Fact]
        public async Task Deleting()
        {
            await CompletedAsync("db.films.insertMany([{ y: 1 }, { y: 1 }, { y: 1 }])");

            var run = await CompletedAsync("db.films.deleteOne({ y: 1 }); db.films.deleteMany({}); db.nothing.deleteMany({})");

            Assert.Equal(["deletedCount=1", "deletedCount=2", "deletedCount=0"], Enumerable.Range(0, 3).Select(i => Row(run, i)));
            Assert.Equal((1, 2, 0), (Affected(run), Affected(run, 1), Affected(run, 2)));
            // Nothing for the tree.
            Assert.Empty(Changed(run));
        }

        [Fact]
        public async Task Finding_one_to_change_it_shows_the_document()
        {
            await CompletedAsync("db.films.insertMany([{ _id: 1, y: 1 }, { _id: 2, y: 2 }])");

            var run = await CompletedAsync("""
                db.films.findOneAndUpdate({}, { $inc: { y: 10 } }, { sort: { _id: -1 } });
                db.films.findOneAndUpdate({ _id: 2 }, { $inc: { y: 10 } }, { returnNewDocument: true, projection: { y: 1, _id: 0 } });
                db.films.findOneAndReplace({ _id: 9 }, { z: 1 }, { upsert: true });
                db.films.findOneAndDelete({ _id: 1 }, { maxTimeMS: 5000 });
                db.films.findOneAndDelete({ _id: 1 })
                """);

            Assert.Equal(["_id=2, y=2", "y=22", "upsertedId=9", "_id=1, y=1", ""], Enumerable.Range(0, 5).Select(i => Row(run, i)));
            Assert.Equal([1, 1, 1, 1, 0], Enumerable.Range(0, 5).Select(i => Affected(run, i)));
            Assert.Equal("{ \"_id\" : 2, \"y\" : 22 } { \"_id\" : 9, \"z\" : 1 }", await DocumentsAsync("films"));
        }

        [Fact]
        public async Task Indexes()
        {
            var run = await CompletedAsync("""
                db.films.createIndex({ year: -1, title: 1 }, { unique: true });
                db.films.createIndex({ year: -1, title: 1 }, { unique: true });
                db.films.createIndex({ a: 1 }, { name: 'mine', sparse: true });
                db.films.dropIndex({ year: -1, title: 1 });
                db.films.dropIndex('mine')
                """);

            Assert.Equal(["index=\"year_-1_title_1\", created=true", "index=\"year_-1_title_1\", created=false", "index=\"mine\", created=true", "index=\"year_-1_title_1\", dropped=true",
                "index=\"mine\", dropped=true"], Enumerable.Range(0, 5).Select(i => Row(run, i)));
            Assert.Equal(-1, run.Finished.GetProperty("recordsAffected").GetInt32());
            Assert.StartsWith("There is an index with these keys", Assert.Single(run.Notices!).GetProperty("message").GetString());
            // MongoDB made the collection for the index.
            Assert.Equal(["films Definition"], Changed(run));
            Assert.Equal(["films"], await CollectionsAsync());
        }

        [Fact]
        public async Task Collections()
        {
            var run = await CompletedAsync("db.createCollection('a b'); db.getCollection('a b').renameCollection('c'); db.c.drop(); db.c.drop()");

            Assert.Equal(["collection=\"a b\", created=true", "collection=\"c\", renamed=true", "collection=\"c\", dropped=true", "collection=\"c\", dropped=false"], Enumerable.Range(0, 4).Select(i => Row(run, i)));
            Assert.StartsWith("There is no collection", Assert.Single(run.Notices!).GetProperty("message").GetString());
            Assert.Equal(["a b List", "c List"], Changed(run));
            Assert.Empty(await CollectionsAsync());
        }

        [Fact]
        public async Task A_pipeline_writes_into_a_collection()
        {
            await CompletedAsync("db.films.insertMany([{ _id: 1 }, { _id: 2 }]); db.old.insertOne({ _id: 9 })");
            var other = $"{Name}_b";

            var run = await CompletedAsync($"db.films.aggregate([{{ $out: 'old' }}]); db.films.aggregate([{{ $match: {{ _id: 1 }} }}, {{ $merge: {{ into: 'merged' }} }}]); db.films.aggregate([{{ $out: {{ db: '{other}', coll: 'far' }} }}])");

            Assert.Equal(["writtenTo=\"old\"", "writtenTo=\"merged\"", $"writtenTo=\"{other}.far\""], Enumerable.Range(0, 3).Select(i => Row(run, i)));
            Assert.Equal(["merged Contents", "old Contents"], Changed(run));
            Assert.Equal("{ \"_id\" : 1 } { \"_id\" : 2 }", await DocumentsAsync("old"));
            Assert.Equal("{ \"_id\" : 1 }", await DocumentsAsync("merged"));
            await _client.DropDatabaseAsync(other);
        }

        // Reads and writes in one text, each done before the next one begins.
        [Fact]
        public async Task An_error_of_the_server_leaves_what_the_commands_before_it_did()
        {
            var run = await RunAsync("db.films.insertOne({ _id: 1 });\ndb.films.find();\ndb.films.insertMany([{ _id: 2 }, { _id: 1 }, { _id: 3 }]);\ndb.films.drop()");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Statement 3 of 4 (line 3): ", Error(run));
            Assert.EndsWith("This is about document 2 of the 3 in the list. The one before it was inserted and stays. Those after it were not tried.", Error(run));
            Assert.Equal("_id=1", Row(run, 1));
            // Also of the part that was done.
            Assert.Equal(2, run.Finished.GetProperty("recordsAffected").GetInt32());
            Assert.Equal("{ \"_id\" : 1 } { \"_id\" : 2 }", await DocumentsAsync("films"));
        }

        [Fact]
        public async Task A_mistake_in_the_text_means_that_nothing_is_written()
        {
            var run = await RunAsync("db.films.insertOne({ _id: 1 });\ndb.films.updateOne({ _id: 1 }, { a: 1 })");

            Assert.StartsWith("Statement 2 of 2 (line 2): ", Error(run));
            Assert.Empty(await CollectionsAsync());
        }

        [Fact]
        public async Task An_unordered_insertMany_goes_on_after_an_error()
        {
            await CompletedAsync("db.films.insertOne({ _id: 1 })");

            var run = await RunAsync("db.films.insertMany([{ _id: 2 }, { _id: 1 }, { _id: 3 }], { ordered: false })");

            Assert.EndsWith("This is about document 2 of the 3 in the list. The other 2 were inserted and stay.", Error(run));
            Assert.Equal(3, await Database.GetCollection<BsonDocument>("films").CountDocumentsAsync("{}"));
        }

        // How a test stops a write: when it has begun for certain.
        private protected async Task<string> StopSlowUpdateAsync(int documents, Func<Task> hasBegun, object? body = null)
        {
            await Database.GetCollection<BsonDocument>("many").InsertManyAsync(Enumerable.Range(0, documents).Select(i => new BsonDocument("_id", i)));
            var (session, _, _) = await Fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await Fixture.ConnectAsync(session, body);
            await using var hub = await session.ListenAsync();
            var executionId = Guid.NewGuid().ToString();
            await MongoServerFixture.PostExecuteAsync(session, connectionId, SlowUpdate, executionId, Name).ShouldBeAsync(HttpStatusCode.Accepted);
            await hasBegun();
            await session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
            var finished = await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(30));
            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            return finished.GetProperty("error").GetString()!;
        }

        private protected Task<long> ChangedDocumentsAsync() => Database.GetCollection<BsonDocument>("many").CountDocumentsAsync("{ s: { $exists: true } }");

        private protected static async Task UntilAsync(Func<Task<bool>> isSo, TimeSpan timeout)
        {
            var clock = Stopwatch.StartNew();
            while (!await isSo())
            {
                Assert.True(clock.Elapsed < timeout, "It never came.");
                await Task.Delay(100);
            }
        }

        private protected async Task<QueryRun> SlowUpdateAtTheRunLimitAsync(int documents)
        {
            await Database.GetCollection<BsonDocument>("many").InsertManyAsync(Enumerable.Range(0, documents).Select(i => new BsonDocument("_id", i)));
            var run = await RunAsync(SlowUpdate, Fixture.Limits);
            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Stopped after 3 seconds, this server's time limit for one run.\nThe updateMany was already sent.", Error(run));
            return run;
        }
    }

    [Collection(MongoCollection.Name)]
    public sealed class MongoWriteTestsOnMongoDb(MongoAppFixture fixture) : MongoWriteTests(fixture)
    {
        // The app ends the session of the write. Without that MongoDB would go on to the last document. A user without any right but to
        // read and write one database may do that too.
        [Fact]
        public async Task A_stopped_updateMany_leaves_a_part()
        {
            await Database.RunCommandAsync<BsonDocument>(BsonDocument.Parse($"{{ createUser: 'writer', pwd: '{MongoAppFixture.UserPassword}', roles: ['readWrite'] }}"));

            var error = await StopSlowUpdateAsync(50_000, () => UntilAsync(async () => await ChangedDocumentsAsync() > 0, TimeSpan.FromSeconds(20)),
                Fixture.ConnectBody("writer", MongoAppFixture.UserPassword, Name));
            await Database.RunCommandAsync<BsonDocument>(new BsonDocument("dropUser", "writer"));

            Assert.StartsWith("Stopped.\nThe updateMany was already sent. What it has changed stays, and that can be nothing, a part or everything", error);
            await Task.Delay(TimeSpan.FromSeconds(2));
            var changed = await ChangedDocumentsAsync();
            Assert.InRange(changed, 1, 49_999);
            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.Equal(changed, await ChangedDocumentsAsync());
        }

        [Fact]
        public async Task The_run_limit_leaves_a_part_too()
        {
            await SlowUpdateAtTheRunLimitAsync(50_000);

            Assert.InRange(await ChangedDocumentsAsync(), 1, 49_999);
        }

        // FerretDB has none.
        [Fact]
        public async Task A_view()
        {
            await CompletedAsync("db.films.insertMany([{ _id: 1, y: 1 }, { _id: 2, y: 2 }])");

            var run = await CompletedAsync("db.createView('new_films', 'films', [{ $match: { y: 2 } }]); db.new_films.find()");

            Assert.Equal(("view=\"new_films\", created=true", "_id=2, y=2"), (Row(run), Row(run, 1)));
            Assert.Equal(["new_films List"], Changed(run));
        }

        // FerretDB refuses it (or leaves it out, where the app refuses it).
        [Fact]
        public async Task A_collation_decides_what_is_changed()
        {
            var run = await CompletedAsync("db.films.insertMany([{ t: 'a' }, { t: 'A' }]); db.films.updateMany({ t: 'a' }, { $set: { x: 1 } }, { collation: { locale: 'en', strength: 2 } })");

            Assert.Equal("matchedCount=2, modifiedCount=2", Row(run, 1));
        }

        // Explaining changes nothing here, also with the two that carry out the rest of the pipeline. The app relies on it (MongoWriteCommand.IsPlan).
        [Theory]
        [InlineData("{ $out: 'made' }")]
        [InlineData("{ $out: 'kept' }")]
        [InlineData("{ $merge: 'made' }")]
        [InlineData("{ $merge: { into: 'kept', whenMatched: 'replace', whenNotMatched: 'insert' } }")]
        public async Task An_explained_out_or_merge_writes_nothing(string stage)
        {
            await CompletedAsync("db.films.insertMany([{ _id: 1, a: 'new' }, { _id: 2, a: 'new' }]); db.kept.insertOne({ _id: 1, a: 'old' })");

            foreach (var verbosity in new[] { "queryPlanner", "executionStats", "allPlansExecution" })
            {
                var run = await CompletedAsync($"db.films.aggregate([{{ $match: {{}} }}, {stage}]).explain('{verbosity}')");

                Assert.Contains("stages=", Row(run));
                Assert.Empty(Changed(run));
                Assert.Equal(["films", "kept"], await CollectionsAsync());
                Assert.Equal("{ \"_id\" : 1, \"a\" : \"old\" }", await DocumentsAsync("kept"));
            }
        }

        // FerretDB takes a validator and doesn't look at it.
        [Fact]
        public async Task A_document_that_breaks_the_rules_of_its_collection_says_which()
        {
            await Database.CreateCollectionAsync("films", new CreateCollectionOptions<BsonDocument>
            {
                Validator = BsonDocument.Parse("{ $jsonSchema: { required: ['title'], properties: { year: { bsonType: 'int', minimum: 1900 } } } }")
            });

            var inserted = await RunAsync("db.films.insertOne({ year: 1800 })");
            var changed = await RunAsync("db.films.insertOne({ title: 'Alien' }); db.films.findOneAndUpdate({}, { $set: { year: 'x' } })");

            Assert.Equal("Document failed validation\nDETAIL: year: comparison failed (rule: {\"minimum\": 1900}, value: 1800)\nmissing: title\nHINT: " + MongoErrorHints.ValidatorHint, Error(inserted));
            Assert.Contains("Document failed validation (DocumentValidationFailure).\nDETAIL: year: type did not match", Error(changed));
        }

        // MongoDB counts 0 after such an error, whatever was changed before it.
        [Fact]
        public async Task An_updateMany_that_fails_in_the_middle_leaves_a_part_and_says_so()
        {
            await CompletedAsync("db.films.insertMany([{ _id: 1, n: 1 }, { _id: 2, n: 'x' }])");

            var run = await RunAsync("db.films.updateMany({}, { $inc: { n: 1 } })");

            Assert.EndsWith("What it had changed before this error, if anything, stays changed.", Error(run));
            Assert.Equal("{ \"_id\" : 1, \"n\" : 2 } { \"_id\" : 2, \"n\" : \"x\" }", await DocumentsAsync("films"));
        }

        // FerretDB has no roles. The right is missing in the server, and the app knows nothing about it.
        [Fact]
        public async Task A_user_without_the_right_gets_the_servers_answer()
        {
            var run = await Fixture.RunAsync("db.films.insertOne({})", "smoke", body: Fixture.ConnectBody(MongoAppFixture.ReaderUser, MongoAppFixture.UserPassword));

            Assert.Equal("not authorized on smoke to execute command insert (Unauthorized).", Error(run));
        }
    }

    [Collection(FerretDbCollection.Name)]
    public sealed class MongoWriteTestsOnFerretDb(FerretDbAppFixture fixture) : MongoWriteTests(fixture)
    {
        // FerretDB doesn't notice that nobody waits any more, and finishes the work: what the message warns of.
        [Fact]
        public async Task A_stopped_updateMany_may_still_be_carried_out()
        {
            var error = await StopSlowUpdateAsync(500, () => Task.Delay(TimeSpan.FromSeconds(1)));

            Assert.StartsWith("Stopped.\nThe updateMany was already sent. FerretDB doesn't stop a command, so it may still be carried out.", error);
            // As a whole or not at all.
            Assert.Equal(0, await ChangedDocumentsAsync());
            await UntilAsync(async () => await ChangedDocumentsAsync() == 500, TimeSpan.FromSeconds(60));
        }

        // MongoDB keeps what was done until the error.
        [Fact]
        public async Task An_updateMany_that_fails_in_the_middle_changes_nothing()
        {
            await CompletedAsync("db.films.insertMany([{ _id: 1, n: 1 }, { _id: 2, n: 'x' }])");

            var run = await RunAsync("db.films.updateMany({}, { $inc: { n: 1 } })");

            Assert.Equal("Failed", Status(run));
            Assert.DoesNotContain("stays changed", Error(run));
            Assert.Equal("{ \"_id\" : 1, \"n\" : 1 } { \"_id\" : 2, \"n\" : \"x\" }", await DocumentsAsync("films"));
        }

        // What FerretDB would do wrong without a word: a view becomes a collection, a collation is left out, and an explained $out empties
        // its collection.
        [Theory]
        [InlineData("db.createView('v', 'films', [])", "FerretDB has no views.")]
        [InlineData("db.createCollection('v', { collation: { locale: 'en' } })", "FerretDB would leave out the collation")]
        [InlineData("db.films.aggregate([{ $out: 'v' }], { collation: { locale: 'en' } })", "FerretDB would leave out the collation")]
        [InlineData("db.films.aggregate([{ $out: 'films' }]).explain()", "FerretDB would carry out a part of this")]
        public async Task What_it_would_do_wrong_is_not_sent(string command, string message)
        {
            await CompletedAsync("db.films.insertOne({ _id: 1 })");

            var run = await RunAsync($"db.films.insertOne({{ _id: 2 }});\n{command}");

            Assert.StartsWith($"Statement 2 of 2 (line 2): {message}", Error(run));
            Assert.Equal("{ \"_id\" : 1 }", await DocumentsAsync("films"));
            Assert.Equal(["films"], await CollectionsAsync());
        }

        // Its own words, before it changes anything.
        [Theory]
        [InlineData("db.films.updateMany({ t: 'a' }, { $set: { x: 1 } }, { collation: { locale: 'en', strength: 2 } })")]
        [InlineData("db.films.findOneAndDelete({ t: 'a' }, { collation: { locale: 'en', strength: 2 } })")]
        [InlineData("db.films.createIndex({ t: 1 }, { collation: { locale: 'en', strength: 2 } })")]
        public async Task A_collation_is_refused_by_the_server(string command)
        {
            await CompletedAsync("db.films.insertOne({ _id: 1, t: 'A' })");

            var run = await RunAsync(command);

            Assert.Equal("Failed", Status(run));
            Assert.Contains("collation", Error(run));
            Assert.Equal("{ \"_id\" : 1, \"t\" : \"A\" }", await DocumentsAsync("films"));
        }

        // MongoDB takes 100,000. The server says it, and nothing is inserted.
        [Fact]
        public async Task An_insertMany_has_at_most_25000_documents()
        {
            var run = await RunAsync($"db.films.insertMany([{string.Concat(Enumerable.Repeat("{},", 25_001))}])");

            Assert.Contains("25000", Error(run));
            Assert.Empty(await CollectionsAsync());
        }
    }
}
