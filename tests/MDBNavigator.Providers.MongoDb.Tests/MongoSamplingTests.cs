using MDBNavigator.Providers.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Diagnostics;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // Users with the same settings share one client and its hundred connections, as all guests of the public demo do. What one of them asks
    // for must not take them all.
    [Collection(FakeServerCollection.Name)]
    public class MongoSamplingTests
    {
        private static readonly IEnumerable<BsonDocument> Collections = [.. Enumerable.Range(0, 200).Select(i => new BsonDocument { { "name", $"c{i:000}" }, { "type", "collection" } })];

        // Lists its collections at once, and never says what is in them.
        private static FakeMongoServer Server() => new()
        {
            Answer = command => command.GetElement(0).Name switch
            {
                "listCollections" => FakeMongoServer.Cursor(command, 0, Collections),
                "find" => FakeMongoServer.Silence,
                _ => FakeMongoServer.Ok()
            }
        };

        private static int Count(FakeMongoServer server, string command) => server.Commands.Count(name => name == command);

        [Fact]
        public async Task Many_autocompletes_that_hang_leave_the_connections_to_the_others()
        {
            await using var server = Server();
            var clients = new List<IDatabaseClient>();
            try
            {
                for (var i = 0; i < 40; i++)
                {
                    clients.Add(await MongoServerTesting.ConnectAsync(server, "shop"));
                }
                var completions = clients.ConvertAll(client => client.Schema.GetCompletionSchema());
                var wait = Stopwatch.StartNew();
                while ((Count(server, "listCollections") < clients.Count || Count(server, "find") < MongoSampling.AtTheSameTime) && wait.Elapsed < MongoServerTesting.Limit)
                {
                    await Task.Delay(20);
                }

                var watch = Stopwatch.StartNew();
                await using (var other = await MongoServerTesting.ConnectAsync(server, "shop"))
                {
                    Assert.Equal(200, (await other.Schema.GetTables().WaitAsync(MongoServerTesting.Limit)).Count());
                }

                // Milliseconds. With all connections taken it was three seconds, after which the client was given up and a new one signed in.
                Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1.5));
                Assert.Equal((MongoSampling.AtTheSameTime, 1), (Count(server, "find"), Count(server, "buildInfo")));

                // Those that got no place end as those that got no answer: with the names alone, and in the same time.
                var schemas = await Task.WhenAll(completions).WaitAsync(MongoServerTesting.Limit);
                Assert.All(schemas, schema => Assert.Equal((200, true, true), (schema.Relations.Count, schema.Truncated, schema.Relations.All(relation => relation.ColumnsUnknown))));
            }
            finally
            {
                foreach (var client in clients)
                {
                    await client.DisposeAsync();
                }
            }
            Assert.Equal(0, MongoServerTesting.ClientsInUse());
        }

        [Fact]
        public async Task Without_a_place_nothing_is_sampled_and_the_tree_goes_on()
        {
            await using var server = Server();
            using var client = new MongoClient(new MongoClientSettings { Server = new MongoServerAddress("127.0.0.1", server.Port), DirectConnection = true });
            var sampling = new MongoSampling();
            using var stop = new CancellationTokenSource();
            var others = Enumerable.Range(0, MongoSampling.AtTheSameTime).Select(_ => sampling.RunAsync(async () => { await Task.Delay(Timeout.Infinite, stop.Token); return 0; }, stop.Token)).ToList();
            var schema = new MongoSchemaReader(client, "shop", null, isFerretDb: false, sampling, new MongoServerTesting.HastyClock());

            // The names are there, and the editor asks for the fields again soon.
            var names = await schema.GetCompletionSchema().WaitAsync(MongoServerTesting.Limit);
            Assert.Equal((200, true, true), (names.Relations.Count, names.Relations.All(relation => relation.ColumnsUnknown), names.ColumnsMissingForNow));
            var error = await Assert.ThrowsAsync<MongoDatabaseException>(() => schema.SampledFieldsAsync("c001", CancellationToken.None).WaitAsync(MongoServerTesting.Limit));

            Assert.Equal(MongoPatience.NoAnswer(MongoPatience.Answer), error.Message);
            Assert.Equal(0, Count(server, "find"));
            Assert.Equal(200, (await schema.GetTables().WaitAsync(MongoServerTesting.Limit)).Count());

            // A place comes back also from one that failed.
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(others).WaitAsync(MongoServerTesting.Limit));
            Assert.Equal(5, await sampling.RunAsync(() => Task.FromResult(5), CancellationToken.None).WaitAsync(MongoServerTesting.Limit));
        }
    }
}
