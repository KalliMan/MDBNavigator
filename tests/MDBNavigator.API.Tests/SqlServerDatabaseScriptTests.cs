using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The scripts about whole databases on MS SQL Server: their text, and that they do what they say when run as generated.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerDatabaseScriptTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerDatabaseScriptTests(SqlServerAppFixture fixture) => _fixture = fixture;

        // Asked with master, as the tree asks with another database than the script is about.
        private static async Task<string> ScriptAsync(ApiSession session, string connectionId, string route, string query = "", HttpStatusCode expected = HttpStatusCode.OK)
        {
            var response = await session.Client.GetAsync($"/api/databaseCommand/{route}/{connectionId}?database=master{query}").ShouldBeAsync(expected);
            var body = await response.Content.ReadAsStringAsync();
            return response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "application/json"
                ? JsonSerializer.Deserialize<string>(body)!
                : body;
        }

        private static async Task<string[]> DatabasesAsync(ApiSession session, string connectionId)
        {
            var response = await session.Client.GetAsync($"/api/databaseSchema/databases/{connectionId}").ShouldBeAsync(HttpStatusCode.OK);
            return (await response.JsonAsync()).GetProperty("databases").Strings("name").ToArray();
        }

        private static async Task RunAsync(ApiSession session, string connectionId, string script, HubListener hub)
        {
            var run = await SqlServerAppFixture.RunAsync(session, connectionId, script, hub, "master");
            Assert.True(run.Finished.GetProperty("status").GetString() == "Completed", $"{run.Finished}\n{script}");
        }

        private static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";

        [Fact]
        public async Task The_text_of_each_script()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = "&name=" + Uri.EscapeDataString("a ]shop");

            Assert.Equal("CREATE DATABASE [MyDatabase];", await ScriptAsync(session, connectionId, "createDatabaseScript"));
            // Neither asks whether the database exists.
            Assert.Equal("-- This deletes the database with everything in it, and can't be undone.\n"
                + "-- SQL Server refuses while someone else is using it. To end their sessions first, take the dashes off the next line.\n"
                + "-- ALTER DATABASE [a ]]shop] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;\n"
                + "DROP DATABASE [a ]]shop];", await ScriptAsync(session, connectionId, "dropDatabaseScript", name));
            Assert.Equal("-- SQL Server refuses while someone else is using the database. To end their sessions first, take the dashes off both lines that begin with ALTER.\n"
                + "-- The database's files keep their names on the disk.\n"
                + "-- ALTER DATABASE [a ]]shop] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;\n"
                + "ALTER DATABASE [a ]]shop] MODIFY NAME = [a ]]shop_new];\n"
                + "-- ALTER DATABASE [a ]]shop_new] SET MULTI_USER;", await ScriptAsync(session, connectionId, "renameDatabaseScript", name));
        }

        [Theory]
        [InlineData("dropDatabaseScript")]
        [InlineData("renameDatabaseScript")]
        public async Task An_empty_name_answers_400(string route)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            await ScriptAsync(session, connectionId, route, "&name=", HttpStatusCode.BadRequest);
        }

        // Browsing a database leaves an idle connection to it in the app's pool, which the server would refuse for: three times in
        // a row, since emptying the pools in time is what can go wrong.
        [Fact]
        public async Task A_database_that_was_browsed_is_renamed_and_dropped()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            for (var round = 0; round < 3; round++)
            {
                var name = $"rt \"]` {Guid.NewGuid():N}";
                var renamed = name + "_new";
                async Task BrowseAsync(string database)
                    => await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database={Uri.EscapeDataString(database)}").ShouldBeAsync(HttpStatusCode.OK);

                var create = await ScriptAsync(session, connectionId, "createDatabaseScript");
                await RunAsync(session, connectionId, create.Replace("[MyDatabase]", Quote(name)), hub);
                Assert.Contains(name, await DatabasesAsync(session, connectionId));

                await BrowseAsync(name);
                await RunAsync(session, connectionId, await ScriptAsync(session, connectionId, "renameDatabaseScript", "&name=" + Uri.EscapeDataString(name)), hub);
                var databases = await DatabasesAsync(session, connectionId);
                Assert.Contains(renamed, databases);
                Assert.DoesNotContain(name, databases);

                await BrowseAsync(renamed);
                await RunAsync(session, connectionId, await ScriptAsync(session, connectionId, "dropDatabaseScript", "&name=" + Uri.EscapeDataString(renamed)), hub);
                databases = await DatabasesAsync(session, connectionId);
                Assert.DoesNotContain(renamed, databases);
                Assert.DoesNotContain(name, databases);
            }
        }
    }
}
