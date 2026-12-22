using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.MySql;
using MySqlConnector;
using System.Net;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests
{
    // SHOW CREATE TABLE and SHOW CREATE VIEW leave parts out when the session's sql_mode is ANSI, ORACLE (MariaDB) or has one of the
    // NO_*_OPTIONS: a view's ALGORITHM, DEFINER and SQL SECURITY, a table's ENGINE, AUTO_INCREMENT, character set, ROW_FORMAT and
    // COMMENT, and on MariaDB a column's AUTO_INCREMENT. The scripts must be complete whatever mode the server's sessions start with.
    // Comparing two scripts can't catch this (both would be short), so the texts are checked.
    // The tests change the server's global sql_mode and put it back. The MySQL and the MariaDB collection each have a container of
    // their own, and the tests of a collection run one after another, so no other test sees the mode. A new collection with
    // DisableParallelization would start a second container with its own fixture.
    // The objects are made in the server's own mode first, and the mode is switched afterwards, so they are the same in every test.
    public abstract class MySqlSqlModeTests
    {
        private const string Triggers = "triggers `aa`, `tr DROP TABLE t; -- x`";

        private readonly MySqlServerFixture _fixture;

        protected MySqlSqlModeTests(MySqlServerFixture fixture) => _fixture = fixture;

        // The routine that is made while the mode is already switched, as it must be written there.
        protected abstract string RoutineInTheMode(string mode);

        // The global mode, the word that has to be in the session's @@sql_mode then (the server expands ANSI), a name for the database.
        protected async Task ScriptsAreCompleteAsync(string mode, string inSessionMode)
        {
            var database = $"scripts_mode_{mode.ToLowerInvariant().Replace(',', '_')}";
            var global = await _fixture.TextAsync("select @@global.sql_mode");
            try
            {
                await _fixture.RunScriptAsync($"""
                    DROP DATABASE IF EXISTS {database}; CREATE DATABASE {database}; USE {database};
                    CREATE TABLE t (id int NOT NULL AUTO_INCREMENT, name varchar(20) NOT NULL DEFAULT 'x' COMMENT 'c', PRIMARY KEY (id))
                        ENGINE=InnoDB AUTO_INCREMENT=7 DEFAULT CHARSET=latin1 COMMENT='the table' ROW_FORMAT=DYNAMIC;
                    CREATE TRIGGER `tr
                    DROP TABLE t; -- x` BEFORE INSERT ON t FOR EACH ROW SET NEW.name = 'y';
                    CREATE TRIGGER aa BEFORE UPDATE ON t FOR EACH ROW SET NEW.name = 'z';
                    CREATE ALGORITHM=MERGE DEFINER=CURRENT_USER SQL SECURITY INVOKER VIEW v AS SELECT id FROM t;
                    DELIMITER //
                    CREATE PROCEDURE p() SQL SECURITY INVOKER COMMENT 'doc' SELECT 1//
                    CREATE FUNCTION f() RETURNS int DETERMINISTIC NO SQL COMMENT 'fc' RETURN 1//
                    DELIMITER ;
                    """);
                await _fixture.RunScriptAsync($"SET GLOBAL sql_mode = '{mode}';");
                await _fixture.RunScriptAsync($"USE {database};\nDELIMITER //\n{RoutineInTheMode(mode)}//\nDELIMITER ;");

                await using var client = await ConnectAsync(database);

                // The session really starts in the mode: otherwise the test proves nothing.
                Assert.Contains(inSessionMode, (string)(await RunAsync(client, "SELECT @@sql_mode"))[0][0]!);

                var table = await client.Scripts.GetCreateTableScript(database, "t");
                Assert.Equal($"-- The table has more than this script makes: {Triggers}.\n{await ReferenceAsync(database, "TABLE", "t", 1)};\n", table);
                Assert.Contains(") ENGINE=InnoDB AUTO_INCREMENT=7 DEFAULT CHARSET=latin1 ", table);
                Assert.Contains(" ROW_FORMAT=DYNAMIC COMMENT='the table'", table);
                Assert.Contains("\n  `id` int", table);
                Assert.Contains(" NOT NULL AUTO_INCREMENT,\n", table);

                var view = await client.Scripts.GetViewDefinition(database, "v");
                // The view is root@localhost's on MariaDB, where the tests sign in as root@%, so the script says that the DEFINER is another user.
                var otherUser = _fixture.IsMariaDb
                    ? "-- Its DEFINER is another user, so only an administrator may run this. Without the DEFINER clause you become the owner.\n"
                    : "";
                Assert.Equal(otherUser + "CREATE OR REPLACE" + (await ReferenceAsync(database, "VIEW", "v", 1))["CREATE".Length..] + ";\n", view);
                Assert.Contains("ALGORITHM=MERGE DEFINER=`root`@`", view);
                Assert.Contains(" SQL SECURITY INVOKER VIEW `v` AS ", view);

                // Routines are written as they were made, and they stay complete in the session's mode too.
                var procedure = await client.Scripts.GetProcedureDefinition(database, "p");
                Assert.Contains(" PROCEDURE `p`()\n    SQL SECURITY INVOKER\n    COMMENT 'doc'\nSELECT 1\n$$\n", procedure);
                Assert.Contains("DEFINER=`root`@`", procedure);
                var function = await client.Scripts.GetProcedureDefinition(database, "f");
                Assert.Contains("    NO SQL\n", function);
                Assert.Contains("    DETERMINISTIC\n", function);
                Assert.Contains("    COMMENT 'fc'\nRETURN 1\n$$\n", function);
                var made = await client.Scripts.GetProcedureDefinition(database, "pm");
                Assert.Contains("SQL SECURITY INVOKER", made);
                Assert.Contains("COMMENT 'made in the mode'", made);
                foreach (var script in new[] { procedure, function, made })
                {
                    Assert.Contains("SET @old_sql_mode = @@sql_mode, sql_mode = '", script);
                    Assert.EndsWith("\nDELIMITER ;\nSET sql_mode = @old_sql_mode;\n", script);
                }

                // The scripts leave the session's own mode as it was: the next one is complete again.
                Assert.Equal(table, await client.Scripts.GetCreateTableScript(database, "t"));
                Assert.Contains(inSessionMode, (string)(await RunAsync(client, "SELECT @@sql_mode"))[0][0]!);
            }
            finally
            {
                await _fixture.RunScriptAsync($"SET GLOBAL sql_mode = '{global}'; DROP DATABASE IF EXISTS {database};");
            }
        }

        // The connection stays in use for the tab, so a script must not leave its empty mode behind, and a cancelled one must not change it.
        [Fact]
        public async Task The_sessions_mode_is_back_after_a_script_and_a_cancelled_one_changes_nothing()
        {
            await using var client = await ConnectAsync(MySqlServerFixture.Database);
            var mode = (string)(await RunAsync(client, "SELECT @@sql_mode"))[0][0]!;
            Assert.NotEqual("", mode);

            await client.Scripts.GetCreateTableScript(MySqlServerFixture.Database, "smoke_items");
            Assert.Equal(mode, (string)(await RunAsync(client, "SELECT @@sql_mode"))[0][0]!);

            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Scripts.GetCreateTableScript(MySqlServerFixture.Database, "smoke_items", cancelled.Token));
            Assert.Equal(mode, (string)(await RunAsync(client, "SELECT @@sql_mode"))[0][0]!);
        }

        // What the server itself says with an empty mode: the whole text.
        private async Task<string> ReferenceAsync(string database, string kind, string name, int column)
        {
            await using var connection = new MySqlConnection($"Server={_fixture.Host};Port={_fixture.Port};User ID={MySqlServerFixture.RootUser};Password={MySqlServerFixture.RootPassword};Database={database};Pooling=false");
            await connection.OpenAsync();
            await using var set = new MySqlCommand("SET SESSION sql_mode = ''", connection);
            await set.ExecuteNonQueryAsync();
            await using var command = new MySqlCommand($"SHOW CREATE {kind} `{name}`", connection);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return reader.GetString(column);
        }

        private async Task<IDatabaseClient> ConnectAsync(string database)
        {
            var settings = new ConnectionSettings
            {
                ServerType = ServerType.MySQL,
                ServerName = _fixture.Host,
                Port = _fixture.Port,
                UserName = MySqlServerFixture.RootUser,
                Password = MySqlServerFixture.RootPassword,
                DatabaseName = database
            };
            var addresses = await Dns.GetHostAddressesAsync(_fixture.Host);
            return await new MySqlProvider().ConnectAsync(settings, addresses.OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork).Take(1).ToList(), database);
        }

        private static async Task<List<object?[]>> RunAsync(IDatabaseClient client, string script)
        {
            var rows = new List<object?[]>();
            await foreach (var item in client.Queries.StreamQuery(script, 100))
            {
                if (item is QueryBatch batch)
                {
                    rows.AddRange(batch.Rows.Select(row => row.ToArray()));
                }
            }
            return rows;
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlSqlModeTestsOnMySql : MySqlSqlModeTests
    {
        public MySqlSqlModeTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }

        protected override string RoutineInTheMode(string mode)
            => "CREATE PROCEDURE pm() SQL SECURITY INVOKER COMMENT 'made in the mode' SELECT 1";

        [Fact]
        public Task Scripts_are_complete_when_the_server_starts_sessions_in_ANSI_mode() => ScriptsAreCompleteAsync("ANSI", "ANSI_QUOTES");
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlSqlModeTestsOnMariaDb : MySqlSqlModeTests
    {
        public MySqlSqlModeTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }

        // ORACLE mode wants a body in PL/SQL's form.
        protected override string RoutineInTheMode(string mode)
            => mode == "ORACLE"
                ? "CREATE PROCEDURE pm() SQL SECURITY INVOKER COMMENT 'made in the mode' AS BEGIN NULL; END"
                : "CREATE PROCEDURE pm() SQL SECURITY INVOKER COMMENT 'made in the mode' SELECT 1";

        [Fact]
        public Task Scripts_are_complete_when_the_server_starts_sessions_in_ANSI_mode() => ScriptsAreCompleteAsync("ANSI", "ANSI_QUOTES");

        [Fact]
        public Task Scripts_are_complete_when_the_server_starts_sessions_in_ORACLE_mode() => ScriptsAreCompleteAsync("ORACLE", "ORACLE");

        [Fact]
        public Task Scripts_are_complete_when_the_server_starts_sessions_without_option_clauses()
            => ScriptsAreCompleteAsync("NO_KEY_OPTIONS,NO_TABLE_OPTIONS,NO_FIELD_OPTIONS", "NO_TABLE_OPTIONS");
    }
}
