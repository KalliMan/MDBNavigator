using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // A collection that isn't there is an empty one for the server, so the app looks for it when a command found nothing.
    [Collection(FakeServerCollection.Name)]
    public class MongoMissingCollectionTests
    {
        // The collections of the server, and what it answers when it is asked for them. Without that it lists them.
        private readonly HashSet<string> _there = ["films"];
        private Func<byte[]>? _list;
        private readonly ConcurrentQueue<BsonDocument> _asked = [];

        private async Task<List<string>> NoticesAsync(string script, string documents = "[]")
        {
            await using var server = new FakeMongoServer
            {
                Answer = command =>
                {
                    switch (command.GetElement(0).Name)
                    {
                        case "listCollections":
                            _asked.Enqueue(command);
                            return _list?.Invoke() ?? FakeMongoServer.Cursor(command, 0, _there.Where(name => command["filter"]["name"] == name).Select(name => new BsonDocument("name", name)));
                        case "count":
                            return FakeMongoServer.Ok(new BsonElement("n", 0));
                        case "distinct":
                            return FakeMongoServer.Ok(new BsonElement("values", new BsonArray()));
                        case "create":
                            _there.Add(command["create"].AsString);
                            return FakeMongoServer.Ok();
                        default:
                            return FakeMongoServer.Cursor(command, 0, BsonSerializer.Deserialize<BsonArray>(documents).Select(document => document.AsBsonDocument));
                    }
                }
            };
            using var client = new MongoClient(MongoClusters.SettingsFor(MongoServerTesting.Settings(server.Port), IPAddress.Loopback, tls: false, new TaskCompletionSource<Exception>()));
            var database = client.GetDatabase("shop");
            var info = new MongoServerInfo(IsFerretDb: false, new Version(8, 0));
            var runner = new MongoQueryRunner(database, MongoWriter.For(MongoServerTesting.Settings(server.Port), database), info, TimeProvider.System);
            var notices = new List<QueryNotice>();
            await Task.Run(async () =>
            {
                await foreach (var _ in runner.StreamQuery(script, batchSize: 500, onNotice: notices.Add))
                {
                }
            }).WaitAsync(MongoServerTesting.Limit);
            Assert.All(notices, notice => Assert.Equal("INFO", notice.Severity));
            return [.. notices.Select(notice => $"{notice.StatementIndex}: {notice.Message}")];
        }

        [Theory]
        [InlineData("db.filmz.find()")]
        [InlineData("db.filmz.findOne()")]
        [InlineData("db.filmz.aggregate([{ $match: {} }])")]
        [InlineData("db.filmz.count()")]
        [InlineData("db.filmz.countDocuments()")]
        [InlineData("db.filmz.estimatedDocumentCount()")]
        [InlineData("db.filmz.distinct('year')")]
        public async Task Nothing_found_in_a_collection_that_is_not_there_says_so(string command)
        {
            Assert.Equal(["0: " + MongoQueryRunner.NoSuchCollection("filmz")], await NoticesAsync(command));

            var asked = Assert.Single(_asked);
            Assert.True(asked["maxTimeMS"].ToInt32() > 0 && asked["nameOnly"].AsBoolean && asked["authorizedCollections"].AsBoolean, asked.ToJson());
        }

        [Fact]
        public async Task Nothing_found_in_one_that_is_there_says_nothing() => Assert.Empty(await NoticesAsync("db.films.find(); db.films.count()"));

        // The question is asked only when it can help.
        [Fact]
        public async Task A_result_with_rows_asks_nothing()
        {
            Assert.Empty(await NoticesAsync("db.filmz.find()", "[{ a: 1 }]"));
            Assert.Empty(_asked);
        }

        [Fact]
        public async Task Each_name_is_looked_for_once_until_something_is_written()
        {
            var notices = await NoticesAsync("db.new.find(); db.films.find(); db.new.find(); db.createCollection('new'); db.new.find()");

            Assert.Equal(["0: " + MongoQueryRunner.NoSuchCollection("new"), "2: " + MongoQueryRunner.NoSuchCollection("new")], notices);
            Assert.Equal(["new", "films", "new"], _asked.Select(command => command["filter"]["name"].AsString));
        }

        // The result is there already. A user who may not list the collections, and a server that says nothing more, change nothing about it.
        [Fact]
        public async Task An_error_of_the_question_is_nobodys_business()
        {
            _list = () => FakeMongoServer.Error(13, "not authorized on shop to execute command { listCollections: 1 }");

            Assert.Empty(await NoticesAsync("db.filmz.find()"));
        }

        [Fact]
        public async Task A_server_that_does_not_answer_the_question_holds_the_result_up_for_seconds_only()
        {
            _list = () => FakeMongoServer.Silence;
            var clock = Stopwatch.StartNew();

            Assert.Empty(await NoticesAsync("db.filmz.find()"));

            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(12));
        }
    }
}
