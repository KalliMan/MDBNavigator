using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Diagnostics;
using System.Net;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // A server that stops answering must not hold a request for ever (MongoPatience): one behind a broken network, or one that does it on
    // purpose. HastyClock makes the half minutes short; every wait has a limit of its own, so none of these can hang.
    [Collection(FakeServerCollection.Name)]
    public class MongoSilentServerTests
    {
        private static readonly TimeProvider Clock = new MongoServerTesting.HastyClock();
        private static readonly MongoServerInfo MongoDb = new(IsFerretDb: false, new Version(8, 0));

        // Without MongoClusters, which has no other clock.
        private static MongoClient Client(FakeMongoServer server, TimeSpan? heartbeat = null)
        {
            var settings = MongoClusters.SettingsFor(MongoServerTesting.Settings(server.Port), IPAddress.Loopback, tls: false, new TaskCompletionSource<Exception>());
            settings.HeartbeatInterval = heartbeat ?? settings.HeartbeatInterval;
            return new MongoClient(settings);
        }

        private static async Task<string> ErrorOf(Task work) => (await Assert.ThrowsAsync<MongoDatabaseException>(() => work.WaitAsync(MongoServerTesting.Limit))).Message;

        [Fact]
        public async Task A_request_of_the_tree_ends_after_half_a_minute()
        {
            await using var server = new FakeMongoServer { Answer = _ => FakeMongoServer.Silence };
            using var client = Client(server);
            var schema = new MongoSchemaReader(client, "shop", null, false, new MongoSampling(), Clock);

            foreach (var request in new Func<Task>[] { () => schema.GetDatabases(), () => schema.GetTables(), () => schema.GetViews(), () => schema.GetTableDefinition("shop", "films") })
            {
                Assert.Equal("The server didn't answer within 30 seconds, so the app stopped waiting.", await ErrorOf(request()));
            }
        }

        // All its commands together, so that a slow server can't take the time once for each batch.
        [Fact]
        public async Task A_list_that_stops_in_the_middle_ends_too()
        {
            await using var server = new FakeMongoServer { Answer = command => command.Contains("getMore") ? FakeMongoServer.Silence : FakeMongoServer.Cursor(command, 7, [new BsonDocument("name", "films")]) };
            using var client = Client(server);

            Assert.Equal(MongoPatience.NoAnswer(MongoPatience.Answer), await ErrorOf(new MongoSchemaReader(client, "shop", null, false, new MongoSampling(), Clock).GetTables()));
        }

        [Fact]
        public async Task A_server_that_sends_a_byte_now_and_then_gets_no_more_time()
        {
            await using var server = new FakeMongoServer { Answer = command => FakeMongoServer.Cursor(command, 0, []) };
            using var client = Client(server);
            // Connects without haste.
            Assert.Empty(await new MongoSchemaReader(client, "shop", null, false, new MongoSampling(), TimeProvider.System).GetTables().WaitAsync(MongoServerTesting.Limit));

            server.Drips = true;

            Assert.Equal(MongoPatience.NoAnswer(MongoPatience.Answer), await ErrorOf(new MongoSchemaReader(client, "shop", null, false, new MongoSampling(), Clock).GetTables()));
        }

        private static async Task DrainAsync(MongoQueryRunner runner, string script, int? commandTimeoutSeconds, CancellationToken ct = default)
        {
            await foreach (var item in runner.StreamQuery(script, 100, commandTimeoutSeconds, ct: ct))
            {
                Assert.True(item is StatementStarted or QueryBatch);
            }
        }

        [Theory]
        [InlineData("db.films.find()", 5, 35)]
        [InlineData("db.films.find().maxTimeMS(2000)", null, 32)]
        [InlineData("db.films.countDocuments()", 5, 35)]
        [InlineData("db.films.estimatedDocumentCount()", 5, 35)]
        [InlineData("db.films.distinct('a')", 5, 35)]
        [InlineData("db.getCollectionNames()", 5, 35)]
        [InlineData("db.stats()", 5, 35)]
        public async Task A_command_ends_half_a_minute_after_its_time_limit(string command, int? commandTimeoutSeconds, int expected)
        {
            await using var server = new FakeMongoServer { Answer = _ => FakeMongoServer.Silence };
            using var client = Client(server);
            var runner = new MongoQueryRunner(client.GetDatabase("shop"), null, MongoDb, Clock);

            Assert.Equal($"The server didn't answer within {expected} seconds, so the app stopped waiting.", await ErrorOf(DrainAsync(runner, command, commandTimeoutSeconds)));
        }

        // MongoDB gets no time with a getMore, and the app counts on by itself.
        [Fact]
        public async Task A_later_batch_that_does_not_come_ends_too()
        {
            await using var server = new FakeMongoServer { Answer = command => command.Contains("getMore") ? FakeMongoServer.Silence : FakeMongoServer.Cursor(command, 7, [new BsonDocument("a", 1)]) };
            using var client = Client(server);

            Assert.StartsWith("The server didn't answer within ", await ErrorOf(DrainAsync(new MongoQueryRunner(client.GetDatabase("shop"), null, MongoDb, Clock), "db.films.find()", 5)));
        }

        // Without any time limit a command may take hours. One whose server is gone altogether ends when the driver's next sign of life
        // doesn't come: every 30 seconds in the app, every second here, and 5 seconds of waiting for it.
        [Fact]
        public async Task A_command_without_a_limit_ends_when_the_server_gives_no_sign_of_life()
        {
            await using var server = new FakeMongoServer { Answer = _ => FakeMongoServer.Silence };
            using var client = Client(server, heartbeat: TimeSpan.FromSeconds(1));
            var run = DrainAsync(new MongoQueryRunner(client.GetDatabase("shop"), null, MongoDb, TimeProvider.System), "db.films.find()", null);
            await WaitForAsync(() => server.Commands.Contains("find"));

            // As long as it answers those, the command goes on.
            Assert.NotSame(run, await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(3))));
            server.Hello = () => FakeMongoServer.Silence;

            Assert.Equal(MongoErrors.ConnectionLost, await ErrorOf(run));
        }

        [Fact]
        public async Task A_silent_connect_ends_after_fifteen_seconds()
        {
            await using var server = new FakeMongoServer { BuildInfo = () => FakeMongoServer.Silence };

            Assert.Equal("The server didn't answer within 15 seconds, so the app stopped waiting.", await ErrorOf(MongoServerTesting.ConnectAsync(server)));
            Assert.Equal(0, MongoServerTesting.ClientsInUse());
        }

        // The user's own Cancel is no error of the server's, and doesn't wait for the limit.
        [Fact]
        public async Task A_cancelled_connect_and_a_cancelled_command_stay_cancelled()
        {
            await using var server = new FakeMongoServer { BuildInfo = () => FakeMongoServer.Silence, Answer = _ => FakeMongoServer.Silence };
            using var client = Client(server);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            var clock = Stopwatch.StartNew();

            var connect = MongoServerTesting.ConnectAsync(server, ct: stop.Token);
            var request = new MongoSchemaReader(client, "shop", null, false, new MongoSampling(), TimeProvider.System).GetTables(stop.Token);
            var command = DrainAsync(new MongoQueryRunner(client.GetDatabase("shop"), null, MongoDb, TimeProvider.System), "db.films.find()", 5, stop.Token);

            foreach (var work in new[] { connect, request, command })
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work.WaitAsync(MongoServerTesting.Limit));
            }
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
        }

        private static async Task WaitForAsync(Func<bool> isThere)
        {
            var clock = Stopwatch.StartNew();
            while (!isThere())
            {
                Assert.True(clock.Elapsed < MongoServerTesting.Limit);
                await Task.Delay(20);
            }
        }
    }
}
