using Testcontainers.MariaDb;
using Testcontainers.MsSql;
using Testcontainers.MySql;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // Only while its one class runs: with the Oracle server it takes about 4 GB.
    public sealed class NeighbourSqlServer : IAsyncLifetime
    {
        private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").WithPassword(SqlServerAppFixture.SaPassword).WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "1024").Build();

        public string Host => _container.Hostname;
        public int Port => _container.GetMappedPublicPort(MsSqlBuilder.MsSqlPort);

        public Task InitializeAsync() => _container.StartAsync();

        public Task DisposeAsync() => _container.DisposeAsync().AsTask();
    }

    public sealed class NeighbourMySql : IAsyncLifetime
    {
        private readonly MySqlContainer _container = new MySqlBuilder("mysql:8.4").WithUsername(MySqlServerFixture.RootUser).WithPassword(MySqlServerFixture.RootPassword)
            .WithCommand("--innodb-buffer-pool-size=32M", "--mysqlx=OFF", "--skip-log-bin").Build();

        internal MySqlCopyServer Server => new(_container.Hostname, _container.GetMappedPublicPort(MySqlBuilder.MySqlPort), false);

        public Task InitializeAsync() => _container.StartAsync();

        public Task DisposeAsync() => _container.DisposeAsync().AsTask();
    }

    public sealed class NeighbourMariaDb : IAsyncLifetime
    {
        private readonly MariaDbContainer _container = new MariaDbBuilder("mariadb:11.8").WithUsername(MySqlServerFixture.RootUser).WithPassword(MySqlServerFixture.RootPassword)
            .WithCommand("--innodb-buffer-pool-size=32M").Build();

        internal MySqlCopyServer Server => new(_container.Hostname, _container.GetMappedPublicPort(MariaDbBuilder.MariaDbPort), true);

        public Task InitializeAsync() => _container.StartAsync();

        public Task DisposeAsync() => _container.DisposeAsync().AsTask();
    }
}
