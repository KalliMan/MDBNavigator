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
            var places = new SqliteWorkPlaces(new SqliteOptions());
            var provider = new SqliteProvider(_files.Open(), places);
            var settings = new ConnectionSettings { ServerType = ServerType.SQLite, ServerName = "", UserName = "", Password = "" };

            await using var client = await provider.ConnectAsync(settings, [], "a.db");

            Assert.Equal(ServerType.SQLite, provider.ServerType);
            Assert.Equal([DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant, DatabaseFeature.Diagram, DatabaseFeature.Plan, DatabaseFeature.CopyToOtherTypes], provider.Features.Order());
            Assert.Equal([.. provider.Features.Concat([DatabaseFeature.EditData, DatabaseFeature.CopyTable, DatabaseFeature.ImportCsv, DatabaseFeature.CopyFromOtherTypes]).Order()],
                new SqliteProvider(_files.Open(allowWrites: true), new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true })).Features.Order());
            Assert.Equal(ServerType.SQLite, client.ServerType);
            Assert.StartsWith("SQLite 3.", client.ProductName);
            Assert.Equal("a.db", client.DataSource);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task The_client_says_whether_files_can_be_changed(bool allowWrites)
        {
            _files.Create("a.db", "create table t(x)");
            var provider = new SqliteProvider(_files.Open(allowWrites: allowWrites), new SqliteWorkPlaces(new SqliteOptions { AllowWrites = allowWrites }));

            await using var client = await provider.ConnectAsync(new ConnectionSettings { ServerType = ServerType.SQLite, ServerName = "", UserName = "", Password = "" }, [], "a.db");

            Assert.Equal(!allowWrites, client.IsReadOnly);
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
            Assert.Single(services, service => service.ServiceType == typeof(IProviderErrorDescriber));
        }

        [Theory]
        [InlineData(0, 10_000_000, 256 << 20, "Sqlite:MaxConcurrentQueries is 0; it must be from 1 to 1000.")]
        [InlineData(2, 0, 256 << 20, "Sqlite:MaxValueBytes is 0; it must be from 1000 to 1000000000.")]
        [InlineData(2, 10_000_000, 0, "Sqlite:MaxMemoryBytes is 0; it must be from 16777216 to 1099511627776.")]
        public void A_limit_can_not_be_switched_off(int queries, int valueBytes, long memoryBytes, string message)
        {
            var options = new SqliteOptions { Folder = "data", MaxConcurrentQueries = queries, MaxValueBytes = valueBytes, MaxMemoryBytes = memoryBytes };

            var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddSqliteProvider(options, _files.Folder, SqliteTestFiles.AppTables));

            Assert.Equal(message, error.Message);
        }

        // All that the folder's registration asks for.
        private sealed class OnlyTheFoldersLogger : IServiceProvider
        {
            public object? GetService(Type serviceType) => NullLogger<SqliteFolder>.Instance;
        }
    }
}
