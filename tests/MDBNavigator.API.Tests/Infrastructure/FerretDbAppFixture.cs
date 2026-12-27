using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;

namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class FerretDbCollection : ICollectionFixture<FerretDbAppFixture>
    {
        public const string Name = "API with FerretDB";
    }

    // One FerretDB 2.7 for every FerretDB test: two containers, itself and the PostgreSQL that keeps its data (with Microsoft's
    // DocumentDB extension, an image FerretDB publishes for each of its versions). Its users are that PostgreSQL's.
    public sealed class FerretDbAppFixture : MongoServerFixture
    {
        private const int FerretDbPort = 27017;
        private const int FerretDbDebugPort = 8088;

        private readonly INetwork _network;
        private readonly IContainer _postgres;
        private readonly IContainer _ferretDb;

        public FerretDbAppFixture()
        {
            _network = new NetworkBuilder().Build();
            _postgres = new ContainerBuilder("ghcr.io/ferretdb/postgres-documentdb:17-0.107.0-ferretdb-2.7.0")
                .WithNetwork(_network)
                .WithNetworkAliases("documentdb")
                .WithEnvironment("POSTGRES_USER", RootUser)
                .WithEnvironment("POSTGRES_PASSWORD", RootPassword)
                .WithEnvironment("POSTGRES_DB", "postgres")
                .Build();
            _ferretDb = new ContainerBuilder("ghcr.io/ferretdb/ferretdb:2.7.0")
                .WithNetwork(_network)
                .DependsOn(_postgres)
                .WithEnvironment("FERRETDB_POSTGRESQL_URL", $"postgres://{RootUser}:{RootPassword}@documentdb:5432/postgres")
                .WithEnvironment("FERRETDB_TELEMETRY", "disable")
                .WithPortBinding(FerretDbPort, assignRandomHostPort: true)
                .WithPortBinding(FerretDbDebugPort, assignRandomHostPort: true)
                // Only ready once its PostgreSQL answers, which starts twice (the image sets the database up first).
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(FerretDbDebugPort).ForPath("/debug/readyz")))
                .Build();
        }

        public override string ProductName => "FerretDB 2.7";

        protected override async Task<(string Host, int Port)> StartServerAsync()
        {
            await _ferretDb.StartAsync();
            return (_ferretDb.Hostname, _ferretDb.GetMappedPublicPort(FerretDbPort));
        }

        protected override async Task StopServerAsync()
        {
            await _ferretDb.DisposeAsync();
            await _postgres.DisposeAsync();
            await _network.DisposeAsync();
        }
    }
}
