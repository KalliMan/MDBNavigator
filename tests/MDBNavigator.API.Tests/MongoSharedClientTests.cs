using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.MongoDb;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // Requests share the driver's clients (MongoClusters): who gets which, and when one ends. The provider alone, against MongoDB. The
    // users' names keep these clients apart from those of the other tests.
    [Collection(MongoCollection.Name)]
    public class MongoSharedClientTests
    {
        private readonly MongoAppFixture _fixture;

        public MongoSharedClientTests(MongoAppFixture fixture) => _fixture = fixture;

        private ConnectionSettings Settings(string user, int? port = null, EncryptionMode mode = EncryptionMode.Require) => new()
        {
            ServerType = ServerType.MongoDB, ServerName = "db", Port = port ?? _fixture.Port, UserName = user, Password = MongoAppFixture.UserPassword,
            Encryption = ConnectionEncryption.Create(mode, true, null)
        };

        private static Task<MongoClusters.Lease> TakeAsync(ConnectionSettings settings) => MongoClusters.Lease.TakeAsync(settings, [IPAddress.Loopback], CancellationToken.None);

        [Fact]
        public async Task The_same_settings_share_a_client_and_others_do_not()
        {
            using var first = await TakeAsync(Settings(MongoAppFixture.ReaderUser));
            using var same = await TakeAsync(Settings(MongoAppFixture.ReaderUser));
            using var otherUser = await TakeAsync(Settings(MongoAppFixture.NothingUser));
            using var otherMode = await TakeAsync(Settings(MongoAppFixture.ReaderUser, mode: EncryptionMode.Prefer));

            Assert.Same(first.Client, same.Client);
            Assert.NotSame(first.Client, otherUser.Client);
            Assert.NotSame(first.Client, otherMode.Client);
            Assert.NotSame(first.Client.Cluster, otherMode.Client.Cluster);
        }

        [Fact]
        public async Task Only_a_client_nobody_uses_is_ended()
        {
            var settings = Settings(MongoAppFixture.OneUser);
            var used = await TakeAsync(settings);

            MongoClusters.EndIdle(DateTime.UtcNow.AddMinutes(1));
            using (var again = await TakeAsync(settings))
            {
                Assert.Same(used.Client, again.Client);
            }

            used.Dispose();
            // A second time does nothing: it must not take away somebody else's.
            used.Dispose();
            MongoClusters.EndIdle(DateTime.UtcNow.AddMinutes(1));
            using var later = await TakeAsync(settings);
            Assert.NotSame(used.Client, later.Client);
            Assert.True(await IsEndedAsync(used.Client));
        }

        // Its threads and connections are gone, not only its entry here: it can't be used any more. That happens in the background.
        private static async Task<bool> IsEndedAsync(IMongoClient client)
        {
            for (var i = 0; i < 50; i++)
            {
                try
                {
                    await client.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));
                }
                catch (ObjectDisposedException)
                {
                    return true;
                }
                await Task.Delay(100);
            }
            return false;
        }

        // A server that has gone, or a network that has: the next request finds out by itself.
        [Fact]
        public async Task A_client_that_gets_no_answer_is_replaced()
        {
            var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            var port = proxy.Port;
            var settings = Settings(MongoAppFixture.ReaderUser, port);
            (await TakeAsync(settings)).Dispose();
            await proxy.DisposeAsync();

            var error = await Assert.ThrowsAsync<MongoDatabaseException>(() => TakeAsync(settings));

            Assert.Equal($"Failed to connect to db:{port}", error.Message);
        }
    }
}
