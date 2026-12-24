using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Net;

namespace MDBNavigator.API.Tests
{
    [Collection(SqliteCollection.Name)]
    public class SqliteFolderTests
    {
        private readonly SqliteAppFixture _fixture;

        public SqliteFolderTests(SqliteAppFixture fixture) => _fixture = fixture;

        [Theory]
        [InlineData("..\\shop.db")]
        [InlineData("../shop.db")]
        [InlineData("SHOP.DB")]
        [InlineData("empty.db")]
        [InlineData("file:shop.db")]
        [InlineData(":memory:")]
        public async Task Only_a_listed_name_is_opened(string name)
        {
            using var client = await _fixture.NewUserAsync();
            var id = await SqliteAppFixture.ConnectAsync(client);
            Assert.Equal($"There is no database \"{name}\" in the server's folder for SQLite files.",
                await (await client.GetAsync($"/api/databaseSchema/tables/{id}?database={Uri.EscapeDataString(name)}").ShouldBeAsync(HttpStatusCode.NotFound)).ErrorMessageAsync());
        }

        // An app with a folder of its own, for what would disturb the other tests.
        private static async Task WithOwnFolderAsync(Func<string, HttpClient, string, Task> test)
        {
            var folder = Directory.CreateTempSubdirectory("mdbnav-tests-sqlite-files-");
            using var factory = new ApiFactory(new Dictionary<string, string> { ["Sqlite:Folder"] = folder.FullName });
            using (var client = await SqliteAppFixture.NewUserAsync(factory))
            {
                await test(folder.FullName, client, await SqliteAppFixture.ConnectAsync(client));
            }
            await factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            File.Delete(factory.AppDbPath);
            if (Directory.Exists(folder.FullName))
            {
                folder.Delete(recursive: true);
            }
        }

        private static async Task<string> TablesErrorAsync(HttpClient client, string id, string database)
            => await (await client.GetAsync($"/api/databaseSchema/tables/{id}?database={database}").ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync();

        [Fact]
        public Task A_file_added_while_the_app_runs_is_in_the_next_answer() => WithOwnFolderAsync(async (folder, client, id) =>
        {
            async Task<string[]> DatabasesAsync()
                => (await (await client.GetAsync($"/api/databaseSchema/databases/{id}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync())
                    .GetProperty("databases").Strings("name");

            Assert.Empty(await DatabasesAsync());
            SqliteAppFixture.CreateDatabase(Path.Combine(folder, "new.db"), "create table t(x);");
            Assert.Equal(["new.db"], await DatabasesAsync());
        });

        [Fact]
        public Task A_file_that_was_not_closed_properly_or_is_damaged_is_an_error() => WithOwnFolderAsync(async (folder, client, id) =>
        {
            // The newest rows of a file in WAL mode, without the -shm file that goes with them.
            var source = Path.Combine(folder, "source");
            using (var writer = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Pooling = false }.ConnectionString))
            {
                writer.Open();
                SqliteAppFixture.Run(writer, "pragma journal_mode=wal; create table t(x);");
                File.Copy(source, Path.Combine(folder, "w.db"));
                File.Copy(source + "-wal", Path.Combine(folder, "w.db-wal"));
            }
            SqliteAppFixture.CreateDatabase(Path.Combine(folder, "damaged.db"), "create table t(x);");
            var bytes = File.ReadAllBytes(Path.Combine(folder, "damaged.db"));
            Array.Fill(bytes, (byte)0xFF, 100, 4096 - 100);
            File.WriteAllBytes(Path.Combine(folder, "damaged.db"), bytes);

            Assert.Equal("The file wasn't closed properly: it has a -wal file next to it but no -shm file. Open it once with the program that writes it.",
                await TablesErrorAsync(client, id, "w.db"));
            Assert.Equal("SQLite Error 11: 'database disk image is malformed'.", await TablesErrorAsync(client, id, "damaged.db"));
        });

        [Fact]
        public Task A_folder_that_is_gone_is_an_error_that_does_not_name_it() => WithOwnFolderAsync(async (folder, client, id) =>
        {
            Directory.Delete(folder);

            Assert.Equal("The server's folder for SQLite files can't be read. Ask the administrator of this server.",
                await TablesErrorAsync(client, id, "a.db"));
        });

        [Fact]
        public void The_app_does_not_start_with_its_own_database_in_the_folder()
        {
            var folder = Directory.CreateTempSubdirectory("mdbnav-tests-sqlite-own-");
            using var factory = new ApiFactory(new Dictionary<string, string> { ["Sqlite:Folder"] = folder.FullName, ["ConnectionStrings:AppDb"] = $"Data Source={Path.Combine(folder.FullName, "app.db")}" });
            var ex = Assert.ThrowsAny<Exception>(() => _ = factory.Server);
            Assert.Contains("holds the app's own database (app.db)", ex.ToString());
            Assert.Empty(folder.GetFileSystemInfos());
            SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }

        [Fact]
        public void The_app_does_not_start_with_a_folder_that_is_not_there()
        {
            var folder = Path.Combine(_fixture.Folder, "nowhere");
            using var factory = new ApiFactory(new Dictionary<string, string> { ["Sqlite:Folder"] = folder });
            var ex = Assert.ThrowsAny<Exception>(() => _ = factory.Server);
            Assert.Contains("is not a folder this app can see.", ex.ToString());
        }
    }
}
