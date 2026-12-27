using MongoDB.Bson;
using MongoDB.Driver;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The gate that every command passes: only those that read. What a user types is refused earlier, with a message (MongoQueryRunner);
    // this is for the features that will send commands of their own.
    [Collection(FakeServerCollection.Name)]
    public class MongoReadingTests
    {
        [Theory]
        [InlineData("{ find: 'films', filter: { a: '$out' } }", true)]
        [InlineData("{ aggregate: 'films', pipeline: [{ $match: { a: { $merge: 1 } } }] }", false)]
        [InlineData("{ aggregate: 'films', pipeline: [{ $match: {} }], cursor: {} }", true)]
        [InlineData("{ aggregate: 'films', pipeline: [{ $out: 'x' }], cursor: {} }", false)]
        [InlineData("{ aggregate: 'films', pipeline: [{ $merge: { into: 'x' } }], cursor: {} }", false)]
        [InlineData("{ aggregate: 'films', pipeline: [{ $facet: { a: [{ $lookup: { from: 'b', pipeline: [{ $out: 'x' }], as: 'c' } }] } }], cursor: {} }", false)]
        [InlineData("{ explain: { find: 'films' }, verbosity: 'executionStats' }", true)]
        [InlineData("{ explain: { aggregate: 'films', pipeline: [{ $out: 'x' }], cursor: {} }, verbosity: 'queryPlanner' }", false)]
        [InlineData("{ explain: { update: 'films', updates: [] } }", false)]
        [InlineData("{ explain: { explain: { find: 'films' } } }", false)]
        [InlineData("{ explain: { } }", false)]
        [InlineData("{ explain: 1 }", false)]
        [InlineData("{ getMore: 1, collection: 'films' }", true)]
        [InlineData("{ listCollections: 1 }", true)]
        [InlineData("{ insert: 'films', documents: [{ }] }", false)]
        [InlineData("{ update: 'films', updates: [] }", false)]
        [InlineData("{ delete: 'films', deletes: [] }", false)]
        [InlineData("{ findAndModify: 'films', remove: true }", false)]
        [InlineData("{ findandmodify: 'films', remove: true }", false)]
        [InlineData("{ bulkWrite: 1 }", false)]
        [InlineData("{ createIndexes: 'films', indexes: [] }", false)]
        [InlineData("{ dropIndexes: 'films', index: '*' }", false)]
        [InlineData("{ drop: 'films' }", false)]
        [InlineData("{ dropDatabase: 1 }", false)]
        [InlineData("{ create: 'films' }", false)]
        [InlineData("{ renameCollection: 'a.b', to: 'a.c' }", false)]
        [InlineData("{ mapReduce: 'films' }", false)]
        [InlineData("{ eval: 'x' }", false)]
        [InlineData("{ FIND: 'films' }", false)]
        public void Only_what_reads_is_read(string command, bool reads) => Assert.Equal(reads, MongoReading.Is(BsonDocument.Parse(command)));

        // From the language to the gate: whatever the reader calls a read passes it.
        [Theory]
        [InlineData("db.films.find({ a: 1 }).sort({ a: 1 })")]
        [InlineData("db.films.findOne()")]
        [InlineData("db.films.find().explain('executionStats')")]
        [InlineData("db.films.find().count()")]
        [InlineData("db.films.aggregate([{ $limit: 1 }])")]
        [InlineData("db.films.aggregate([{ $limit: 1 }]).explain()")]
        [InlineData("db.films.countDocuments({ a: 1 })")]
        [InlineData("db.films.estimatedDocumentCount()")]
        [InlineData("db.films.distinct('a')")]
        [InlineData("db.films.getIndexes()")]
        [InlineData("db.getCollectionNames()")]
        [InlineData("db.getCollectionInfos()")]
        [InlineData("db.stats()")]
        public void Every_reading_command_passes(string text) => Assert.True(MongoReading.Is(MongoReadCommand.From(MongoScriptTesting.Command(text), 500, null).Command));

        [Fact]
        public async Task A_command_that_writes_never_reaches_the_server_by_the_way_for_reading()
        {
            await using var server = new FakeMongoServer();
            using var client = new MongoClient($"mongodb://127.0.0.1:{server.Port}/?directConnection=true");
            var database = client.GetDatabase("shop");

            await Assert.ThrowsAsync<NotSupportedException>(() => MongoCommands.RunAsync(database, new BsonDocument("drop", "films"), default));
            await Assert.ThrowsAsync<NotSupportedException>(() => MongoCursor.ReadAllAsync(database, BsonDocument.Parse("{ aggregate: 'films', pipeline: [{ $out: 'x' }], cursor: {} }"), false, default));

            Assert.Empty(server.Commands);
        }

        [Fact]
        public void A_connection_that_may_only_read_has_no_writer()
        {
            using var client = new MongoClient("mongodb://127.0.0.1:1/?directConnection=true");
            var settings = MongoServerTesting.Settings(27017);

            Assert.Equal("shop", MongoWriter.For(settings, client.GetDatabase("shop"))?.DatabaseName);
            Assert.Null(MongoWriter.For(settings with { IsReadOnly = true }, client.GetDatabase("shop")));
        }
    }
}
