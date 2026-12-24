using MDBNavigator.Providers.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public sealed class SqliteProviderTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();

        public void Dispose() => _files.Dispose();

        [Fact]
        public async Task A_connection_to_a_file()
        {
            _files.Create("a.db", "create table t(x);");
            var provider = new SqliteProvider(_files.Open());
            var settings = new ConnectionSettings { ServerType = ServerType.SQLite, ServerName = "", UserName = "", Password = "" };

            await using var client = await provider.ConnectAsync(settings, [], "a.db");

            Assert.Equal(ServerType.SQLite, provider.ServerType);
            Assert.Empty(provider.Features);
            Assert.Equal(ServerType.SQLite, client.ServerType);
            Assert.StartsWith("SQLite 3.", client.ProductName);
            Assert.Equal("a.db", client.DataSource);
        }

        [Fact]
        public void Nothing_is_registered_without_a_folder()
        {
            var services = new ServiceCollection();

            services.AddSqliteProvider(new SqliteOptions { Folder = "  " }, _files.Folder, SqliteTestFiles.AppTables);

            Assert.Empty(services);
        }

        [Fact]
        public void A_relative_folder_starts_at_the_apps_folder()
        {
            Directory.CreateDirectory(_files["data"]);
            _files.Create(Path.Combine("data", "a.db"), "create table t(x);");
            var services = new ServiceCollection();

            services.AddSqliteProvider(new SqliteOptions { Folder = "data" }, _files.Folder, SqliteTestFiles.AppTables);

            var registration = Assert.Single(services, service => service.ServiceType == typeof(SqliteFolder));
            var folder = (SqliteFolder)registration.ImplementationFactory!(new OnlyTheFoldersLogger());
            Assert.Equal(["a.db"], folder.Databases());
            Assert.Single(services, service => service.ServiceType == typeof(IDatabaseProvider));
        }

        // All that the folder's registration asks for.
        private sealed class OnlyTheFoldersLogger : IServiceProvider
        {
            public object? GetService(Type serviceType) => NullLogger<SqliteFolder>.Instance;
        }
    }
}
