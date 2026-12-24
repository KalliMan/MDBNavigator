using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Connections.Domain;
using MDBNavigator.Providers.Sqlite;
using Microsoft.Data.Sqlite;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // With the app's real database, so a table that gets another name fails here and doesn't switch the check off in silence.
    [Collection(SqliteCollection.Name)]
    public class SqliteOwnDatabaseTests
    {
        private readonly SqliteAppFixture _fixture;

        public SqliteOwnDatabaseTests(SqliteAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_copy_of_the_apps_database_is_not_shown()
        {
            using var client = await _fixture.NewUserAsync();
            var copy = Path.Combine(_fixture.Folder, "backup.db");
            using (var app = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _fixture.Factory.AppDbPath, Pooling = false }.ConnectionString))
            {
                app.Open();
                using var command = app.CreateCommand();
                command.CommandText = "vacuum into $copy;";
                command.Parameters.AddWithValue("$copy", copy);
                command.ExecuteNonQuery();
                command.CommandText = "select name from sqlite_schema where type = 'table';";
                using var reader = command.ExecuteReader();
                var tables = new List<string>();
                while (reader.Read())
                {
                    tables.Add(reader.GetString(0));
                }
                Assert.Subset(tables.ToHashSet(), AppDb.TellingTables.ToHashSet());
            }
            try
            {
                var id = await SqliteAppFixture.ConnectAsync(client);
                var databases = await (await client.GetAsync($"/api/databaseSchema/databases/{id}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.Equal(["second.sqlite", "shop.db"], databases.GetProperty("databases").Strings("name"));
                Assert.Equal("There is no database \"backup.db\" in the server's folder for SQLite files.",
                    await (await client.GetAsync($"/api/databaseSchema/tables/{id}?database=backup.db").ShouldBeAsync(HttpStatusCode.NotFound)).ErrorMessageAsync());
            }
            finally
            {
                File.Delete(copy);
            }
        }

        // The provider can't see the module's limit. A longer name would be listed and then refused by the connect validator.
        [Fact]
        public void The_longest_file_name_is_the_longest_database_name_of_a_request()
            => Assert.Equal(SavedConnectionLimits.DatabaseNameMaxLength, SqliteFolder.NameMaxLength);
    }
}
