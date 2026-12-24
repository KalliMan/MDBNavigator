using MDBNavigator.Connections.Application;
using MDBNavigator.Providers.Abstractions;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The guard is for hosts: a server type without a network never reaches it. No app and no database.
    public class SqliteConnectorTests
    {
        private sealed class ThrowingGuard : IConnectionGuard
        {
            public Task<IReadOnlyList<IPAddress>> GetAllowedAddressesAsync(string host, ServerType serverType, CancellationToken ct = default)
                => throw new InvalidOperationException("The guard was asked.");
        }

        private sealed class RecordingProvider : IDatabaseProvider
        {
            public RecordingProvider(ServerType serverType) => ServerType = serverType;

            public ServerType ServerType { get; }
            public IReadOnlySet<DatabaseFeature> Features => new HashSet<DatabaseFeature>();
            public IReadOnlyList<IPAddress>? Addresses { get; private set; }

            public Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default)
            {
                Addresses = addresses;
                return Task.FromResult<IDatabaseClient>(null!);
            }
        }

        // The cache is only for requests on a connection that exists.
        private static DatabaseConnector Connector(IDatabaseProvider provider) => new([provider], new ThrowingGuard(), null!);

        [Fact]
        public async Task SQLite_is_opened_without_asking_the_guard_and_without_addresses()
        {
            var provider = new RecordingProvider(ServerType.SQLite);

            await Connector(provider).OpenAsync(new ConnectionSettings { ServerType = ServerType.SQLite, ServerName = "", UserName = "", Password = "" });

            Assert.Empty(provider.Addresses!);
        }

        [Fact]
        public async Task PostgreSQL_asks_the_guard()
        {
            var settings = new ConnectionSettings { ServerType = ServerType.PostgreSQL, ServerName = "db.example.test", Port = 5432, UserName = "u", Password = "p" };

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Connector(new RecordingProvider(ServerType.PostgreSQL)).OpenAsync(settings));

            Assert.Equal("The guard was asked.", error.Message);
        }
    }
}
