using MDBNavigator.API.Tests.Infrastructure;
using MySqlConnector;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The scripts about whole databases on MySQL and MariaDB: their text, and that they do what they say when run as generated.
    // Every test drops its databases again: the schema tests list all of the server's.
    public abstract class MySqlDatabaseScriptTests
    {
        private readonly MySqlServerFixture _fixture;

        protected MySqlDatabaseScriptTests(MySqlServerFixture fixture) => _fixture = fixture;

        private string Server => _fixture.IsMariaDb ? "MariaDB" : "MySQL";

        // Asked with "smoke", another database than the script is about.
        private static async Task<string> ScriptAsync(ApiSession session, string connectionId, string route, string query = "", HttpStatusCode expected = HttpStatusCode.OK)
        {
            var response = await session.Client.GetAsync($"/api/databaseCommand/{route}/{connectionId}?database={MySqlServerFixture.Database}{query}").ShouldBeAsync(expected);
            var body = await response.Content.ReadAsStringAsync();
            return response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "application/json"
                ? JsonSerializer.Deserialize<string>(body)!
                : body;
        }

        private static string About(string name) => "&name=" + Uri.EscapeDataString(name);

        private static async Task<string[]> DatabasesAsync(ApiSession session, string connectionId)
        {
            var response = await session.Client.GetAsync($"/api/databaseSchema/databases/{connectionId}").ShouldBeAsync(HttpStatusCode.OK);
            return (await response.JsonAsync()).GetProperty("databases").Strings("name").ToArray();
        }

        private static async Task<string> RunAsync(ApiSession session, string connectionId, string script, HubListener hub, string expected = "Completed")
        {
            var run = await MySqlServerFixture.RunAsync(session, connectionId, script, hub);
            Assert.True(run.Finished.GetProperty("status").GetString() == expected, $"{run.Finished}\n{script}");
            return script;
        }

        private static string Quote(string name) => "`" + name.Replace("`", "``") + "`";

        // What SHOW CREATE DATABASE says after the name: the character set and collation, and on MySQL the encryption.
        private async Task<string> OptionsAsync(string database)
        {
            await using var connection = new MySqlConnection(
                $"Server={_fixture.Host};Port={_fixture.Port};User ID={MySqlServerFixture.RootUser};Password={MySqlServerFixture.RootPassword};Pooling=false");
            await connection.OpenAsync();
            await using var command = new MySqlCommand($"SHOW CREATE DATABASE {Quote(database)}", connection);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return reader.GetString(1)[$"CREATE DATABASE {Quote(database)}".Length..];
        }

        private Task<long> TablesAsync(string database)
            => _fixture.ScalarAsync($"select count(*) from information_schema.tables where table_schema = '{database}' and table_type = 'BASE TABLE'");

        private Task DropAsync(params string[] databases)
            => _fixture.RunScriptAsync(string.Join("\n", databases.Select(database => $"DROP DATABASE IF EXISTS {Quote(database)};")));

        private async Task<(ApiSession Session, string ConnectionId)> ConnectedAsync()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            return (session, await _fixture.ConnectAsync(session));
        }

        [Fact]
        public async Task The_text_of_the_create_and_drop_scripts()
        {
            var (session, connectionId) = await ConnectedAsync();
            using var signedIn = session;

            Assert.Equal("CREATE DATABASE `MyDatabase`;", await ScriptAsync(session, connectionId, "createDatabaseScript"));
            // Without asking whether it exists.
            Assert.Equal("-- This deletes the database with everything in it, and can't be undone.\nDROP DATABASE `a``shop`;",
                await ScriptAsync(session, connectionId, "dropDatabaseScript", About("a`shop")));
        }

        [Theory]
        [InlineData("dropDatabaseScript")]
        [InlineData("renameDatabaseScript")]
        public async Task An_empty_name_answers_400(string route)
        {
            var (session, connectionId) = await ConnectedAsync();
            using var signedIn = session;

            await ScriptAsync(session, connectionId, route, "&name=", HttpStatusCode.BadRequest);
        }

        [Fact]
        public async Task Renaming_a_missing_database_answers_404()
        {
            var (session, connectionId) = await ConnectedAsync();
            using var signedIn = session;

            await ScriptAsync(session, connectionId, "renameDatabaseScript", About("no_such_database"), HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task A_database_is_renamed_by_moving_its_tables_and_dropped()
        {
            var (session, connectionId) = await ConnectedAsync();
            using var signedIn = session;
            await using var hub = await session.ListenAsync();
            var name = $"rt \"]` {Guid.NewGuid():N}";
            var renamed = name + "_new";

            try
            {
                var create = await ScriptAsync(session, connectionId, "createDatabaseScript");
                await RunAsync(session, connectionId, create.Replace("`MyDatabase`", Quote(name)), hub);
                Assert.Contains(name, await DatabasesAsync(session, connectionId));
                await _fixture.RunScriptAsync($"""
                    ALTER DATABASE {Quote(name)} CHARACTER SET latin1 COLLATE latin1_bin;
                    USE {Quote(name)};
                    CREATE TABLE parent (id int NOT NULL PRIMARY KEY);
                    CREATE TABLE child (id int NOT NULL PRIMARY KEY, pid int, FOREIGN KEY (pid) REFERENCES parent (id));
                    INSERT INTO parent VALUES (1), (2);
                    INSERT INTO child VALUES (10, 1), (11, 2), (12, 2);
                    CREATE VIEW v_child AS SELECT id FROM child;
                    """);
                await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database={Uri.EscapeDataString(name)}").ShouldBeAsync(HttpStatusCode.OK);
                var options = await OptionsAsync(name);
                Assert.Contains("latin1_bin", options);

                var rename = await ScriptAsync(session, connectionId, "renameDatabaseScript", About(name));
                Assert.Equal($"-- {Server} can't rename a database. This makes a new one and moves the tables into it.\n"
                    + "-- Not moved: views, procedures, functions, events and permissions. Make them again in the new database.\n"
                    + "-- Views in this database: `v_child`.\n"
                    + $"CREATE DATABASE {Quote(renamed)}{options};\n"
                    + "RENAME TABLE\n"
                    + $"    {Quote(name)}.`child` TO {Quote(renamed)}.`child`,\n"
                    + $"    {Quote(name)}.`parent` TO {Quote(renamed)}.`parent`;\n"
                    + "-- When everything is in the new database:\n"
                    + $"-- DROP DATABASE {Quote(name)};", rename);
                await RunAsync(session, connectionId, rename, hub);

                Assert.Contains(renamed, await DatabasesAsync(session, connectionId));
                Assert.Equal(options, await OptionsAsync(renamed));
                Assert.Equal(2, await TablesAsync(renamed));
                Assert.Equal(0, await TablesAsync(name));
                Assert.Equal(2, await _fixture.ScalarAsync($"select count(*) from {Quote(renamed)}.parent"));
                Assert.Equal(3, await _fixture.ScalarAsync($"select count(*) from {Quote(renamed)}.child"));

                await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database={Uri.EscapeDataString(renamed)}").ShouldBeAsync(HttpStatusCode.OK);
                foreach (var database in new[] { name, renamed })
                {
                    await RunAsync(session, connectionId, await ScriptAsync(session, connectionId, "dropDatabaseScript", About(database)), hub);
                    Assert.DoesNotContain(database, await DatabasesAsync(session, connectionId));
                }
            }
            finally
            {
                await DropAsync(name, renamed);
            }
        }

        // The server refuses to move a table with a trigger to another database, so the whole RENAME TABLE fails and nothing moves.
        // The names have a line break and a backtick: they must not leave the comments.
        [Fact]
        public async Task A_table_with_a_trigger_is_named_and_nothing_is_moved()
        {
            var (session, connectionId) = await ConnectedAsync();
            using var signedIn = session;
            await using var hub = await session.ListenAsync();
            var name = $"tr`\n{Guid.NewGuid():N}";
            var renamed = name + "_new";

            try
            {
                // No USE: the mysql client reads that line by line, and the name has a line break.
                var database = Quote(name);
                await _fixture.RunScriptAsync($"""
                    CREATE DATABASE {database};
                    CREATE TABLE {database}.plain (a int);
                    CREATE TABLE {database}.{Quote("with\ntrigger")} (a int);
                    CREATE TRIGGER {database}.t_one BEFORE INSERT ON {database}.{Quote("with\ntrigger")} FOR EACH ROW SET NEW.a = 1;
                    CREATE TRIGGER {database}.t_two AFTER INSERT ON {database}.{Quote("with\ntrigger")} FOR EACH ROW SET @x = 1;
                    CREATE VIEW {database}.{Quote("v\nDROP TABLE plain")} AS SELECT 1 AS x;
                    """);
                var options = await OptionsAsync(name);
                var oneLine = Quote(name).Replace('\n', ' ');

                var rename = await ScriptAsync(session, connectionId, "renameDatabaseScript", About(name));

                Assert.Equal($"-- {Server} can't rename a database. This makes a new one and moves the tables into it.\n"
                    + "-- Not moved: views, procedures, functions, events and permissions. Make them again in the new database.\n"
                    + "-- Views in this database: `v DROP TABLE plain`.\n"
                    + $"-- Tables with triggers, which {Server} moves only without them (drop the triggers first, and make them again afterwards): `with trigger`.\n"
                    + $"CREATE DATABASE {Quote(renamed)}{options};\n"
                    + "RENAME TABLE\n"
                    + $"    {Quote(name)}.`plain` TO {Quote(renamed)}.`plain`,\n"
                    + $"    {Quote(name)}.`with\ntrigger` TO {Quote(renamed)}.`with\ntrigger`;\n"
                    + "-- When everything is in the new database:\n"
                    + $"-- DROP DATABASE {oneLine};", rename);

                await RunAsync(session, connectionId, rename, hub, "Failed");

                Assert.Equal(2, await TablesAsync(name));
                Assert.Equal(0, await TablesAsync(renamed));
            }
            finally
            {
                await DropAsync(name, renamed);
            }
        }

        [Fact]
        public async Task A_long_list_of_views_is_cut_and_a_database_without_tables_has_no_rename_table()
        {
            var (session, connectionId) = await ConnectedAsync();
            using var signedIn = session;
            var name = $"views_{Guid.NewGuid():N}";

            try
            {
                await _fixture.RunScriptAsync($"CREATE DATABASE {name};\nUSE {name};\n"
                    + string.Join("\n", Enumerable.Range(10, 23).Select(i => $"CREATE VIEW v{i} AS SELECT 1 AS x;")));

                var rename = await ScriptAsync(session, connectionId, "renameDatabaseScript", About(name));

                Assert.Contains("\n-- Views in this database: " + string.Join(", ", Enumerable.Range(10, 20).Select(i => $"`v{i}`")) + " and 3 more.\n", rename);
                Assert.DoesNotContain("RENAME TABLE", rename);
            }
            finally
            {
                await DropAsync(name);
            }
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlDatabaseScriptTestsOnMySql : MySqlDatabaseScriptTests
    {
        public MySqlDatabaseScriptTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlDatabaseScriptTestsOnMariaDb : MySqlDatabaseScriptTests
    {
        public MySqlDatabaseScriptTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
