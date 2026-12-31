using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The scripts about whole databases on PostgreSQL: their text, and that they do what they say when run as generated.
    [Collection(ApiCollection.Name)]
    public class DatabaseScriptTests
    {
        private readonly AppFixture _fixture;

        public DatabaseScriptTests(AppFixture fixture) => _fixture = fixture;

        private static async Task<string> ScriptAsync(ApiSession session, string connectionId, string route, string query = "", HttpStatusCode expected = HttpStatusCode.OK)
        {
            var response = await session.Client.GetAsync($"/api/databaseCommand/{route}/{connectionId}?database={AppFixture.Database}{query}").ShouldBeAsync(expected);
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
            var run = await session.RunAsync(connectionId, script, hub);
            Assert.True(run.Finished.GetProperty("status").GetString() == "Completed", $"{run.Finished}\n{script}");
        }

        private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

        [Fact]
        public async Task The_text_of_each_script()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            var name = "&name=" + Uri.EscapeDataString("a \"shop\"");

            Assert.Equal("CREATE DATABASE \"MyDatabase\";", await ScriptAsync(session, connectionId, "createDatabaseScript"));
            // Neither asks whether the database exists.
            Assert.Equal("-- This deletes the database with everything in it, and can't be undone.\n"
                + "-- PostgreSQL refuses while someone else is connected to it. From version 13 on, WITH (FORCE) before the semicolon ends their sessions.\n"
                + "DROP DATABASE \"a \"\"shop\"\"\";", await ScriptAsync(session, connectionId, "dropDatabaseScript", name));
            Assert.Equal("-- PostgreSQL refuses while someone else is connected to the database.\n"
                + "ALTER DATABASE \"a \"\"shop\"\"\" RENAME TO \"a \"\"shop\"\"_new\";", await ScriptAsync(session, connectionId, "renameDatabaseScript", name));
        }

        [Theory]
        [InlineData("dropDatabaseScript")]
        [InlineData("renameDatabaseScript")]
        public async Task An_empty_name_answers_400(string route)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();

            await ScriptAsync(session, connectionId, route, "&name=", HttpStatusCode.BadRequest);
        }

        // Browsing a database leaves an idle connection to it in the app's pool, which the server would refuse for: three times in
        // a row, since emptying the pools in time is what can go wrong.
        [Fact]
        public async Task A_database_that_was_browsed_is_renamed_and_dropped()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            for (var round = 0; round < 3; round++)
            {
                var name = $"rt \"]` {Guid.NewGuid():N}";
                var renamed = name + "_new";
                async Task BrowseAsync(string database)
                    => await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database={Uri.EscapeDataString(database)}").ShouldBeAsync(HttpStatusCode.OK);

                var create = await ScriptAsync(session, connectionId, "createDatabaseScript");
                await RunAsync(session, connectionId, create.Replace("\"MyDatabase\"", Quote(name)), hub);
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
