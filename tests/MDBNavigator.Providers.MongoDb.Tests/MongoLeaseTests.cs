using MDBNavigator.Providers.Abstractions;
using MongoDB.Bson;
using System.Net;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // A hold on a shared client (MongoClusters.Lease) must come back whatever happens. One that is lost keeps the client, its threads and
    // its connections for as long as the app runs.
    [Collection(FakeServerCollection.Name)]
    public class MongoLeaseTests
    {
        [Fact]
        public async Task A_disposed_client_gives_its_hold_back()
        {
            await using var server = new FakeMongoServer { Answer = command => FakeMongoServer.Cursor(command, 0, [new BsonDocument { { "name", "films" }, { "type", "collection" } }]) };
            var client = await MongoServerTesting.ConnectAsync(server, "shop");

            Assert.Equal("MongoDB 8.0", client.ProductName);
            Assert.Equal(["films"], (await client.Schema.GetTables().WaitAsync(MongoServerTesting.Limit)).Select(table => table.Name));
            Assert.Equal(1, MongoServerTesting.ClientsInUse());

            await client.DisposeAsync();
            Assert.Equal(0, MongoServerTesting.ClientsInUse());
        }

        // A name with a dot: from the query bar's address, or from the connection's Database field.
        [Theory]
        [InlineData(null, "a.b")]
        [InlineData("a.b", null)]
        [InlineData("a.b", "shop")]
        public async Task A_name_no_database_can_have_is_refused_before_anything_is_sent(string? connectionDatabase, string? database)
        {
            await using var server = new FakeMongoServer();

            var error = await Assert.ThrowsAsync<MongoDatabaseException>(() => new MongoProvider().ConnectAsync(
                MongoServerTesting.Settings(server.Port, connectionDatabase), [IPAddress.Loopback], database).WaitAsync(MongoServerTesting.Limit));

            Assert.Equal("There can't be a MongoDB database named \"a.b\": such a name has no dot and no null character.", error.Message);
            Assert.Empty(server.Commands);
            Assert.Equal(0, MongoServerTesting.ClientsInUse());
        }

        [Fact]
        public async Task A_client_that_cannot_be_made_gives_its_hold_back()
        {
            await using var server = new FakeMongoServer();
            var settings = MongoServerTesting.Settings(server.Port);
            var lease = await MongoClusters.Lease.TakeAsync(settings, [IPAddress.Loopback], CancellationToken.None).WaitAsync(MongoServerTesting.Limit);

            // The driver's own refusal, which the check of the name keeps away otherwise.
            Assert.Throws<ArgumentException>(() => MongoDatabaseClient.Create(settings, lease, "a.b"));

            Assert.Equal(0, MongoServerTesting.ClientsInUse());
        }

        // Someone closes the tab while the client is being looked at. The others would each have had to connect and sign in anew.
        [Fact]
        public async Task A_request_that_is_given_up_leaves_the_shared_client_to_the_others()
        {
            var isSilent = false;
            var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var server = new FakeMongoServer
            {
                Answer = _ =>
                {
                    if (!Volatile.Read(ref isSilent))
                    {
                        return FakeMongoServer.Ok();
                    }
                    asked.TrySetResult();
                    return FakeMongoServer.Silence;
                }
            };
            await (await MongoServerTesting.ConnectAsync(server)).DisposeAsync();

            Volatile.Write(ref isSilent, true);
            using var stop = new CancellationTokenSource();
            var givenUp = MongoServerTesting.ConnectAsync(server, ct: stop.Token);
            await asked.Task.WaitAsync(MongoServerTesting.Limit);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => givenUp);
            Volatile.Write(ref isSilent, false);

            await using (await MongoServerTesting.ConnectAsync(server))
            {
                // Each new client begins with this command.
                Assert.Single(server.Commands, "buildInfo");
            }
            Assert.Equal(0, MongoServerTesting.ClientsInUse());
        }

        // The Database field with only spaces is an empty one for the sign-in, so it is here too.
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public async Task Without_a_database_it_is_test(string? database)
        {
            string? asked = null;
            await using var server = new FakeMongoServer
            {
                Answer = command =>
                {
                    asked = command["$db"].AsString;
                    return FakeMongoServer.Cursor(command, 0, []);
                }
            };
            await using var client = await MongoServerTesting.ConnectAsync(server, database);

            Assert.Empty(await client.Schema.GetTables().WaitAsync(MongoServerTesting.Limit));
            Assert.Equal("test", asked);
        }
    }
}
