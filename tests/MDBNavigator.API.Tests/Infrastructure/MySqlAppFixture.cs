using DotNet.Testcontainers.Containers;
using Testcontainers.MySql;

namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class MySqlCollection : ICollectionFixture<MySqlAppFixture>
    {
        public const string Name = "API with MySQL";
    }

    // One MySQL 8.4 container for every MySQL test.
    public sealed class MySqlAppFixture : MySqlServerFixture
    {
        private readonly MySqlContainer _container = new MySqlBuilder("mysql:8.4")
            .WithDatabase(Database)
            .WithUsername(RootUser)
            .WithPassword(RootPassword)
            // Less memory than the defaults: about 420 MB after the start (it grows to 1 GB in a full run).
            .WithCommand("--innodb-buffer-pool-size=32M", "--innodb-redo-log-capacity=16M", "--mysqlx=OFF", "--table-open-cache=400", "--skip-log-bin",
                MaxConnectionsOption)
            .Build();

        public override bool IsMariaDb => false;
        protected override DockerContainer Container => _container;
        protected override int ContainerPort => MySqlBuilder.MySqlPort;

        // An index on an expression: MariaDB has none.
        protected override string OwnSchema => "CREATE TABLE schema_functional (b varchar(20) NULL, KEY IX_lower ((lower(b))));";

        protected override Task<ExecResult> ExecScriptAsync(string sql) => _container.ExecScriptAsync(sql);
    }
}
