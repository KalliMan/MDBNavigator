using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.MongoDb;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Net;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests
{
    // The guard checks one address, and the driver must keep to it: a replica set tells its clients the addresses of its members, and a
    // hostile server could name one inside this server's own network. Here the set's one member says it is localhost:<port>, where
    // this test listens. Without the app, but with the real provider. The server has no users, so it also shows a connect without one.
    public sealed class MongoDirectConnectionTests : IAsyncLifetime
    {
        private readonly TcpListener _named = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _visits = [];
        private IContainer _container = null!;
        private int _port;

        public async Task InitializeAsync()
        {
            _named.Start();
            _port = ((IPEndPoint)_named.LocalEndpoint).Port;
            _ = CountVisitsAsync();
            // In the container it does listen on that port, or it wouldn't take itself for the member.
            _container = new ContainerBuilder("mongo:8.0")
                .WithCommand("--replSet", "rs0", "--port", $"{_port}", "--bind_ip_all", "--wiredTigerCacheSizeGB", "0.25")
                .WithPortBinding(_port, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Waiting for connections"))
                .Build();
            await _container.StartAsync();
            using var client = Client(direct: true);
            await client.GetDatabase("admin").RunCommandAsync<BsonDocument>(
                BsonDocument.Parse($"{{ replSetInitiate: {{ _id: 'rs0', members: [{{ _id: 0, host: 'localhost:{_port}' }}] }} }}"));
        }

        public async Task DisposeAsync()
        {
            _named.Stop();
            await _container.DisposeAsync();
        }

        private async Task CountVisitsAsync()
        {
            while (true)
            {
                try
                {
                    var visit = await _named.AcceptTcpClientAsync();
                    lock (_visits)
                    {
                        _visits.Add(visit);
                    }
                }
                catch (Exception)
                {
                    // Stopped.
                    return;
                }
            }
        }

        private int Visits
        {
            get
            {
                lock (_visits)
                {
                    return _visits.Count;
                }
            }
        }

        private MongoClient Client(bool direct) => new(new MongoClientSettings
        {
            Server = new MongoServerAddress("127.0.0.1", _container.GetMappedPublicPort(_port)), DirectConnection = direct, ServerSelectionTimeout = TimeSpan.FromSeconds(5)
        });

        // Straight after the set was made its member isn't the primary yet, or already is: a connect works on both.
        [Fact]
        public async Task The_provider_never_goes_to_the_address_a_server_names()
        {
            var settings = new ConnectionSettings
            {
                ServerType = ServerType.MongoDB, ServerName = "127.0.0.1", Port = _container.GetMappedPublicPort(_port), UserName = "", Password = ""
            };
            await using (var client = await new MongoProvider().ConnectAsync(settings, [IPAddress.Loopback]))
            {
                Assert.Equal("MongoDB 8.0", client.ProductName);
                Assert.Contains("local", (await client.Schema.GetDatabases()).Select(database => database.Name));
                // Long enough for the driver to look at the list of members and act on it.
                await Task.Delay(TimeSpan.FromSeconds(2));
                Assert.Equal(0, Visits);
            }

            // The other way round, so that the fact above says something: a driver that isn't told so does go there.
            using var follower = Client(direct: false);
            await Assert.ThrowsAnyAsync<Exception>(() => follower.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1)));
            Assert.NotEqual(0, Visits);
        }
    }
}
