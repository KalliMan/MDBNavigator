using Testcontainers.MariaDb;
using Testcontainers.MySql;

namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class MySqlPairCollection : ICollectionFixture<MySqlPairFixture>
    {
        public const string Name = "MySQL and MariaDB";
    }

    // A MySQL and a MariaDB server at once, for a copy from one to the other. Without an app and its PostgreSQL containers, which
    // MySqlAppFixture and MariaDbAppFixture have: both of those together need more memory than the tests of one server type may.
    // Both have the same host name, so that nothing can take it for the mark of a server.
    public sealed class MySqlPairFixture : IAsyncLifetime
    {
        private readonly MySqlContainer _mySql = new MySqlBuilder("mysql:8.4")
            .WithUsername(MySqlServerFixture.RootUser)
            .WithPassword(MySqlServerFixture.RootPassword)
            .WithHostname("db")
            // With the binary log, which the other MySQL containers skip: one test logs statements.
            .WithCommand("--innodb-buffer-pool-size=32M", "--innodb-redo-log-capacity=16M", "--mysqlx=OFF", "--table-open-cache=400")
            .Build();
        private readonly MariaDbContainer _mariaDb = new MariaDbBuilder("mariadb:11.8")
            .WithUsername(MySqlServerFixture.RootUser)
            .WithPassword(MySqlServerFixture.RootPassword)
            .WithHostname("db")
            .WithCommand("--innodb-buffer-pool-size=32M")
            .Build();

        internal MySqlCopyServer MySql { get; private set; } = null!;
        internal MySqlCopyServer MariaDb { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            await Task.WhenAll(_mySql.StartAsync(), _mariaDb.StartAsync());
            MySql = new MySqlCopyServer(_mySql.Hostname, _mySql.GetMappedPublicPort(MySqlBuilder.MySqlPort), false);
            MariaDb = new MySqlCopyServer(_mariaDb.Hostname, _mariaDb.GetMappedPublicPort(MariaDbBuilder.MariaDbPort), true);
        }

        public async Task DisposeAsync()
        {
            await _mySql.DisposeAsync();
            await _mariaDb.DisposeAsync();
        }
    }
}
