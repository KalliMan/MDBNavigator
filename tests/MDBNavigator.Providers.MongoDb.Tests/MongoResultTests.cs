using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Collections.Concurrent;
using System.Net;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // How the answers of a server become batches: which of them has which columns, and what each further call for the rest asks for.
    [Collection(FakeServerCollection.Name)]
    public class MongoResultTests
    {
        private static readonly MongoServerInfo MongoDb = new(IsFerretDb: false, new Version(8, 0));
        private static readonly MongoServerInfo FerretDb = new(IsFerretDb: true, new Version(2, 7));

        private static async Task<List<QueryBatch>> RunAsync(FakeMongoServer server, string script, int batchSize = 500, int? maxRows = null, MongoServerInfo? info = null,
            int? commandTimeoutSeconds = null)
        {
            using var client = Client(server);
            var runner = new MongoQueryRunner(client.GetDatabase("shop"), null, info ?? MongoDb, TimeProvider.System);
            var batches = new List<QueryBatch>();
            await DrainAsync().WaitAsync(MongoServerTesting.Limit);
            return batches;

            async Task DrainAsync()
            {
                await foreach (var item in runner.StreamQuery(script, batchSize, commandTimeoutSeconds, maxRows))
                {
                    if (item is QueryBatch batch)
                    {
                        batches.Add(batch);
                    }
                }
            }
        }

        private static MongoClient Client(FakeMongoServer server)
            => new(MongoClusters.SettingsFor(MongoServerTesting.Settings(server.Port), IPAddress.Loopback, tls: false, new TaskCompletionSource<Exception>()));

        private static FakeMongoServer Answering(IEnumerable<string> documents)
        {
            var all = documents.Select(BsonDocument.Parse).ToList();
            return new() { Answer = command => FakeMongoServer.Cursor(command, 0, all) };
        }

        private static string Columns(QueryBatch batch) => batch.Columns is null ? "-" : string.Join(", ", batch.Columns.Select(column => $"{column.Name}: {column.DataTypeName}"));

        // Its fields made a column without a value in any row, and its types could make another one "mixed".
        [Fact]
        public async Task A_document_beyond_the_row_limit_leaves_no_trace()
        {
            await using var server = Answering([.. Enumerable.Repeat("{ a: 1 }", 10), "{ a: 'x', only_here: 1 }"]);

            var batch = Assert.Single(await RunAsync(server, "db.films.find()", maxRows: 10));

            Assert.True(batch.Truncated);
            Assert.Equal((10, "a: int"), (batch.Rows.Count, Columns(batch)));
        }

        [Fact]
        public async Task So_does_a_value_beyond_it()
        {
            await using var server = new FakeMongoServer { Answer = _ => FakeMongoServer.Ok(new BsonElement("values", new BsonArray { 1, 2, "x" })) };

            var batch = Assert.Single(await RunAsync(server, "db.films.distinct('a')", maxRows: 2));

            Assert.Equal((2, "a: int"), (batch.Rows.Count, Columns(batch)));
        }

        // The grid measures a new column when it hears of it, and never again: its first value has to come with it.
        [Theory]
        // Full by the number of rows.
        [InlineData(2, 1)]
        // And by their size: a megabyte.
        [InlineData(500, 600_000)]
        public async Task A_column_comes_with_the_first_document_that_has_it(int batchSize, int length)
        {
            var text = new string('x', length);
            await using var server = Answering([$"{{ a: '{text}' }}", $"{{ a: '{text}' }}", "{ a: 5, late: 'y' }"]);

            var batches = await RunAsync(server, "db.films.find()", batchSize);

            Assert.Equal(["a: string", "a: mixed, late: string"], batches.Select(Columns));
            Assert.Equal([2, 1], batches.Select(batch => batch.Rows.Count));
        }

        // FerretDB works on when nobody waits any more, and only a time limit in each call ends that. MongoDB refuses one in a getMore.
        [Theory]
        [InlineData(true, "db.getCollectionNames()")]
        [InlineData(true, "db.films.find()")]
        [InlineData(false, "db.getCollectionNames()")]
        [InlineData(false, "db.films.find()")]
        public async Task Each_further_call_has_a_time_limit_for_FerretDB_and_none_for_MongoDB(bool isFerretDb, string script)
        {
            var calls = new ConcurrentQueue<BsonDocument>();
            await using var server = Counting(calls);

            await RunAsync(server, script, info: isFerretDb ? FerretDb : MongoDb, commandTimeoutSeconds: 60);

            Assert.Equal(3, calls.Count);
            Assert.All(calls.Skip(1), call => Assert.Equal("getMore", call.GetElement(0).Name));
            Assert.All(calls.Skip(1), call => Assert.Equal(isFerretDb, call.Contains("maxTimeMS")));
            Assert.All(calls.Where(call => call.Contains("maxTimeMS")), call => Assert.InRange(call["maxTimeMS"].ToInt32(), 1, 60_000));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task So_have_the_lists_of_the_tree(bool isFerretDb)
        {
            var calls = new ConcurrentQueue<BsonDocument>();
            await using var server = Counting(calls);
            using var client = Client(server);

            await new MongoSchemaReader(client, "shop", null, isFerretDb, new MongoSampling(), TimeProvider.System).GetTables().WaitAsync(MongoServerTesting.Limit);

            Assert.Equal(["listCollections", "getMore", "getMore"], calls.Select(call => call.GetElement(0).Name));
            Assert.Equal([true, isFerretDb, isFerretDb], calls.Select(call => call.Contains("maxTimeMS")));
        }

        // Three answers for every list.
        private static FakeMongoServer Counting(ConcurrentQueue<BsonDocument> calls) => new()
        {
            Answer = command =>
            {
                calls.Enqueue(command);
                return FakeMongoServer.Cursor(command, calls.Count < 3 ? 7 : 0, [new BsonDocument("name", $"c{calls.Count}")]);
            }
        };
    }
}
