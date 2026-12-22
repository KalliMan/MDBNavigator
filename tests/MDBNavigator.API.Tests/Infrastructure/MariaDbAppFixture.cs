using DotNet.Testcontainers.Containers;
using Testcontainers.MariaDb;

namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class MariaDbCollection : ICollectionFixture<MariaDbAppFixture>
    {
        public const string Name = "API with MariaDB";
    }

    // One MariaDB 11.8 container for every MariaDB test.
    public sealed class MariaDbAppFixture : MySqlServerFixture
    {
        public const string Ed25519User = "schema_ed25519";
        public const string Ed25519Password = "Schema-ed25519-1";

        private readonly MariaDbContainer _container = new MariaDbBuilder("mariadb:11.8")
            .WithDatabase(Database)
            .WithUsername(RootUser)
            .WithPassword(RootPassword)
            .WithCommand("--innodb-buffer-pool-size=32M", MaxConnectionsOption)
            .Build();

        // A third app, with the demo on and this MariaDB as its second sample.
        public DemoMariaDbAppFixture Demo { get; private set; } = null!;

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            // Its settings name the server, so only now.
            Demo = new DemoMariaDbAppFixture(Host, Port);
            await Demo.InitializeAsync();
        }

        public override async Task DisposeAsync()
        {
            if (Demo is not null)
            {
                await Demo.DisposeAsync();
            }
            await base.DisposeAsync();
        }

        public override bool IsMariaDb => true;
        protected override DockerContainer Container => _container;
        protected override int ContainerPort => MariaDbBuilder.MariaDbPort;

        // What only MariaDB has: a sequence (listed by neither tables nor views), a table with history, and an account that
        // signs in with ed25519, which the driver can't do without a package this app doesn't use.
        protected override string OwnSchema => """
            CREATE SEQUENCE schema_numbers;
            CREATE TABLE schema_versioned (a int NOT NULL PRIMARY KEY) WITH SYSTEM VERSIONING;
            INSTALL SONAME 'auth_ed25519';
            CREATE USER 'schema_ed25519'@'%' IDENTIFIED VIA ed25519 USING PASSWORD('Schema-ed25519-1');
            """;

        protected override Task<ExecResult> ExecScriptAsync(string sql) => _container.ExecScriptAsync(sql);
    }
}
