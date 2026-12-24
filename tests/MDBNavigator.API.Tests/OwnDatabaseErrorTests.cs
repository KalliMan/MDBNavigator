using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // An error of the app's own database (accounts, saved connections, saved queries) is the server's trouble, not the request's, and
    // SQLite's words about the app's tables are not for the browser. Each test has an app of its own, whose database it breaks. No container.
    public class OwnDatabaseErrorTests
    {
        private static void ChangeAppDatabase(ApiFactory factory, string sql)
        {
            using var app = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = factory.AppDbPath, Pooling = false }.ConnectionString);
            app.Open();
            SqliteAppFixture.Run(app, sql);
        }

        private static async Task DisposeAsync(ApiFactory factory)
        {
            await factory.DisposeAsync();
            // The pool still holds the app's own file open.
            SqliteConnection.ClearAllPools();
            File.Delete(factory.AppDbPath);
        }

        [Fact]
        public async Task A_failed_read_is_a_server_error_in_plain_words()
        {
            using var factory = new ApiFactory();
            using (var client = await SqliteAppFixture.NewUserAsync(factory))
            {
                await client.GetAsync("/api/savedQueries").ShouldBeAsync(HttpStatusCode.OK);
                // What a half-restored backup or a file of another version gives: the table the request reads isn't there.
                ChangeAppDatabase(factory, "alter table saved_queries rename to saved_queries_gone;");

                var response = await client.GetAsync("/api/savedQueries").ShouldBeAsync(HttpStatusCode.InternalServerError);

                Assert.Equal("The app could not use its own database. Please try again later.", await response.ErrorMessageAsync());
                var body = await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain("saved_queries", body);
                Assert.DoesNotContain("SQLite", body);
                // The app's own entry in the log: an error, with SQLite's number (1: the SQL or a name in it) and without its words.
                var logged = Assert.Single(factory.Log.With("GET /api/savedQueries"));
                Assert.StartsWith("Error The app's own database failed for GET /api/savedQueries with SQLite error 1: SqliteException", logged);
                Assert.DoesNotContain("saved_queries", logged);
            }
            await DisposeAsync(factory);
        }

        // Entity Framework wraps an error of a save in its own exception, which was a server error before too.
        [Fact]
        public async Task A_failed_save_is_a_server_error_without_SQLites_words()
        {
            using var factory = new ApiFactory();
            using (var client = await SqliteAppFixture.NewUserAsync(factory))
            {
                ChangeAppDatabase(factory, "create trigger refuse before insert on saved_queries begin select raise(abort, 'words of the database'); end;");

                var response = await client.PostAsJsonAsync("/api/savedQueries", new { name = "Smoke", text = "select 1" }).ShouldBeAsync(HttpStatusCode.InternalServerError);

                Assert.Equal("An unexpected error occurred.", await response.ErrorMessageAsync());
                Assert.DoesNotContain("words of the database", await response.Content.ReadAsStringAsync());
                Assert.DoesNotContain("words of the database", Assert.Single(factory.Log.With("POST /api/savedQueries")));
            }
            await DisposeAsync(factory);
        }
    }
}
