using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions.TableData;
using MDBNavigator.Providers.MySql;
using MySqlConnector;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Edit Data on MySQL and MariaDB; mirrors SqlServerTableDataTests. Written once, run against both servers. What a change did is
    // always read by another connection (DumpAsync, which knows nothing of the provider's code), and always for all rows: a wrong
    // row changed is as bad as a wrong value. The tables are in a database of their own, made for each test and dropped after it,
    // because the schema tests list every database. Tests that change a global variable put it back; the tests of a collection run
    // one after another (see MySqlSqlModeTests).
    public abstract class MySqlTableDataTests
    {
        private const string Database = "edit_data";
        private const string UserPassword = "Edit-data-1";
        private const string RowChanged = "The row was changed or deleted since it was loaded. Nothing was saved; reload and try again.";
        private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(20);

        private readonly MySqlServerFixture _fixture;

        protected MySqlTableDataTests(MySqlServerFixture fixture) => _fixture = fixture;

        // ---- Helpers ----

        private sealed record Env(MySqlTableDataTests Tests, ApiSession Session, HubListener Hub, string ConnectionId, string? User) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                await Hub.DisposeAsync();
                Session.Dispose();
                await Tests._fixture.RunScriptAsync($"DROP DATABASE IF EXISTS {Database};" + (User is null ? "" : $" DROP USER IF EXISTS '{User}'@'%';"));
            }

            private Task<HttpResponseMessage> PostAsync(string action, object body) => Session.Client.PostAsJsonAsync($"/api/tableData/{action}/{ConnectionId}", body);

            public Task<HttpResponseMessage> RowsAsync(string table, string? filter = null)
                => PostAsync("rows", new { database = Database, schema = Database, table, filter });

            public Task<HttpResponseMessage> ApplyAsync(string table, object[] changes)
                => PostAsync("apply", new { database = Database, schema = Database, table, changes });

            public async Task<string> ScriptAsync(string table, object[] changes)
                => (await (await PostAsync("script", new { database = Database, schema = Database, table, changes }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync())
                    .GetProperty("script").GetString()!;

            public async Task<JsonElement> LoadAsync(string table, string? filter = null)
                => await (await RowsAsync(table, filter).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            // Applies, and expects that it went through.
            public async Task SaveAsync(string table, object[] changes)
            {
                var body = await (await ApplyAsync(table, changes).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.True(body.GetProperty("applied").GetBoolean(), body.ToString());
                Assert.Equal(changes.Length, body.GetProperty("rowsAffected").GetInt32());
                Assert.False(body.GetProperty("mayBeSaved").GetBoolean());
            }

            // Applies, and expects that this change (0-based) fails, that the answer doesn't doubt that nothing was saved, and
            // that this is true.
            public async Task<string> FailAsync(string table, int failedChange, object[] changes)
            {
                var before = await Tests.DumpAsync(table);
                var body = await (await ApplyAsync(table, changes).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.False(body.GetProperty("applied").GetBoolean(), body.ToString());
                Assert.Equal(0, body.GetProperty("rowsAffected").GetInt32());
                Assert.Equal(failedChange, body.GetProperty("failedChange").GetInt32());
                Assert.False(body.GetProperty("mayBeSaved").GetBoolean());
                Assert.Equal(before, await Tests.DumpAsync(table));
                return body.GetProperty("error").GetString()!;
            }

            // Applies, and expects a 400 before anything was run.
            public async Task<string> RefuseAsync(string table, params object[] changes)
            {
                var before = await Tests.DumpAsync(table);
                var message = await (await ApplyAsync(table, changes).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync();
                Assert.Equal(before, await Tests.DumpAsync(table));
                return message;
            }

            // The review script, run by the app's own Run, as after "Open as script".
            public async Task RunAsync(string script)
            {
                var run = await MySqlServerFixture.RunAsync(Session, ConnectionId, script, Hub, Database);
                Assert.True(run.Finished.GetProperty("error").ValueKind == JsonValueKind.Null, run.Finished.ToString());
            }
        }

        // The tests' database, empty, and a signed-in tab connected to it: as root, or as a new user who may only read the table
        // `anchor` until the test grants more. A new name each time, so that the pool has no old connection of that user.
        private async Task<Env> NewEnvAsync(bool asNewUser = false)
        {
            var user = asNewUser ? $"edit_{Guid.NewGuid():N}"[..16] : null;
            await _fixture.RunScriptAsync($"DROP DATABASE IF EXISTS {Database}; CREATE DATABASE {Database};"
                + (user is null ? "" : $" CREATE TABLE {Database}.anchor (x int); CREATE USER '{user}'@'%' IDENTIFIED BY '{UserPassword}'; GRANT SELECT ON {Database}.anchor TO '{user}'@'%';"));
            var (session, _, _) = await _fixture.App.NewUserAsync();
            var connectionId = await _fixture.ConnectAsync(session, user is null
                ? _fixture.ConnectBody(databaseName: Database)
                : _fixture.ConnectBody(user, UserPassword, Database));
            return new Env(this, session, await session.ListenAsync(), connectionId, user);
        }

        private MySqlConnection Root(string database) => new(new MySqlConnectionStringBuilder
        {
            Server = _fixture.Host, Port = (uint)_fixture.Port, UserID = MySqlServerFixture.RootUser, Password = MySqlServerFixture.RootPassword,
            Database = database, Pooling = false, AllowZeroDateTime = true, TreatTinyAsBoolean = false, GuidFormat = MySqlGuidFormat.None, AllowUserVariables = true
        }.ConnectionString);

        private static async Task ExecAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        // Several statements in one go; a trigger's body needs no DELIMITER here, because the driver sends the text as it is.
        private async Task ExecAsync(string sql, string database = Database)
        {
            await using var connection = Root(database);
            await connection.OpenAsync();
            await ExecAsync(connection, sql);
        }

        // Creates a table named edit_<guid> from a script that writes @T for it.
        private async Task<string> NewTableAsync(string script)
        {
            var table = $"edit_{Guid.NewGuid():N}";
            await ExecAsync(script.Replace("@T", table));
            return table;
        }

        // All rows, a line each: texts as UTF-8 hex, so that a lost character or a blank at the end shows.
        private async Task<string> DumpAsync(string table)
        {
            await using var connection = Root(Database);
            await connection.OpenAsync();
            // All rows, also while a test limits the server's SELECTs.
            await ExecAsync(connection, "SET time_zone = '+00:00', sql_select_limit = 18446744073709551615");
            await using var command = new MySqlCommand($"SELECT * FROM `{table}` ORDER BY 1", connection);
            await using var reader = await command.ExecuteReaderAsync();
            var types = (await reader.GetColumnSchemaAsync()).Select(column => ((MySqlDbColumn)column).ProviderType).ToList();
            var dump = new StringBuilder();
            while (await reader.ReadAsync())
            {
                dump.AppendJoin(" | ", types.Select((type, i) => reader.IsDBNull(i) ? "NULL"
                    : type is MySqlDbType.Decimal or MySqlDbType.NewDecimal ? reader.GetMySqlDecimal(i).ToString()
                    : reader.GetValue(i) switch
                    {
                        byte[] bytes => "0x" + Convert.ToHexString(bytes),
                        string text => "'" + Convert.ToHexString(Encoding.UTF8.GetBytes(text)) + "'",
                        MySqlDateTime t => string.Create(CultureInfo.InvariantCulture, $"{t.Year}-{t.Month}-{t.Day} {t.Hour}:{t.Minute}:{t.Second} {t.Microsecond}"),
                        var value => Convert.ToString(value, CultureInfo.InvariantCulture)
                    })).Append('\n');
            }
            return dump.ToString();
        }

        // The first column of each row, a line each, read in UTC.
        private async Task<string> LinesAsync(string sql)
        {
            await using var connection = Root(Database);
            await connection.OpenAsync();
            await ExecAsync(connection, "SET time_zone = '+00:00'");
            await using var command = new MySqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var lines = new StringBuilder();
            while (await reader.ReadAsync())
            {
                lines.Append(reader.GetString(0)).Append('\n');
            }
            return lines.ToString();
        }

        // Sets a global variable, for the connections made after it, and puts it back when disposed.
        private async Task<IAsyncDisposable> GlobalAsync(string variable, string value)
        {
            var before = await _fixture.TextAsync($"SELECT @@GLOBAL.{variable}");
            string Literal(string text) => long.TryParse(text, out _) ? text : $"'{text}'";
            await ExecAsync($"SET GLOBAL {variable} = {Literal(value)}", "");
            return new Restore(() => ExecAsync($"SET GLOBAL {variable} = {Literal(before)}", ""));
        }

        private sealed class Restore(Func<Task> restore) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync() => await restore();
        }

        private static string?[][] ValuesOf(JsonElement body)
            => body.GetProperty("rows").EnumerateArray()
                .Select(row => row.GetProperty("values").EnumerateArray().Select(v => v.GetString()).ToArray())
                .ToArray();

        private static string[] NamesOf(JsonElement body)
            => body.GetProperty("columns").EnumerateArray().Select(column => column.GetProperty("name").GetString()!).ToArray();

        private static object Cell(string column, string? value, string? original = null) => new { column, value, original };
        private static object Update(string[] key, params object[] cells) => new { kind = "Update", key, cells };
        private static object Insert(params object[] cells) => new { kind = "Insert", key = (string[]?)null, cells };
        private static object Delete(params string[] key) => new { kind = "Delete", key, cells = Array.Empty<object>() };

        // ---- The server's row limit ----

        // The limit once cut the list of the key's columns to its first, and the delete of the loaded row took another one.
        [Fact]
        public async Task A_servers_row_limit_does_not_make_Apply_change_another_row()
        {
            var server = new MySqlCopyServer(_fixture.Host, _fixture.Port, _fixture.IsMariaDb);
            // For the whole test: each request of the app opens a connection of its own.
            await using var limit = await server.WithGlobalAsync("sql_select_limit", "1");
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (a int, b int, PRIMARY KEY (a, b)); INSERT INTO @T VALUES (1, 1), (1, 2), (2, 2);");
            var loaded = await env.LoadAsync(table, "b = 1");
            // The key as the app reads it, which is what the UI sends back.
            var key = loaded.GetProperty("columns").EnumerateArray().Select((column, i) => (Position: column.GetProperty("keyPosition"), Value: ValuesOf(loaded)[0][i]!))
                .Where(column => column.Position.ValueKind != JsonValueKind.Null)
                .OrderBy(column => column.Position.GetInt32())
                .Select(column => column.Value)
                .ToArray();
            await ExecAsync($"DELETE FROM `{table}` WHERE b = 1");

            Assert.Equal(RowChanged, await env.FailAsync(table, 0, [Delete(key)]));
            Assert.Equal(["1", "1"], key);
            Assert.Contains("WHERE `a` = 1 AND `b` = 1;", await env.ScriptAsync(table, [Delete(key)]));
            // Nor does the limit cut what the user's filter finds.
            Assert.Equal(2, ValuesOf(await env.LoadAsync(table, "b = 2")).Length);
        }

        // ---- Rows ----

        [Fact]
        public async Task Rows_describe_the_columns()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id bigint NOT NULL, code char(2) NOT NULL, seen timestamp(3) NULL, total bigint GENERATED ALWAYS AS (id * 2) VIRTUAL,
                    data varbinary(4) DEFAULT NULL, place point, name varchar(5) DEFAULT 'x', kind enum('a','b'), PRIMARY KEY (code, id));
                INSERT INTO @T (id, code, seen, data, place) VALUES (2, 'a', '2026-01-05 10:00:00.5', X'00FF', ST_GeomFromText('POINT(1 1)')), (1, 'b', NULL, NULL, NULL), (1, 'a', NULL, NULL, NULL);
                """);

            var body = await env.LoadAsync(table);

            Assert.True(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("readOnlyReason").ValueKind);
            Assert.False(body.GetProperty("hasMore").GetBoolean());
            var bigint = _fixture.IsMariaDb ? "bigint(20)" : "bigint";
            Assert.Equal(
                [
                    $"id {bigint} Number 2 False -", "code char(2) Text 1 False -", "seen timestamp(3) (UTC) DateTime - False -", $"total {bigint} Number - True Generated",
                    "data varbinary(4) Binary - False Binary", "place point Binary - False Binary", "name varchar(5) Text - True -", "kind enum('a','b') Text - False -",
                ],
                body.GetProperty("columns").EnumerateArray().Select(c => string.Join(' ',
                    new[] { "name", "dataTypeName", "category", "keyPosition", "hasDefault", "readOnly" }
                        .Select(name => c.GetProperty(name)).Select(v => v.ValueKind == JsonValueKind.Null ? "-" : v.ToString()))));
            // In the key's order.
            Assert.Equal(["a1", "a2", "b1"], ValuesOf(body).Select(r => r[1] + r[0]));
            Assert.Equal("0x00FF", ValuesOf(body)[1][4]);
        }

        [Fact]
        public async Task At_most_a_thousand_rows_come_and_long_values_are_cut()
        {
            await using var env = await NewEnvAsync();
            // From the digits: a recursive WITH stops at 1,000 rows.
            var table = await NewTableAsync("""
                CREATE TABLE d (n int); INSERT INTO d VALUES (0), (1), (2), (3), (4), (5), (6), (7), (8), (9);
                CREATE TABLE @T (id int PRIMARY KEY, v longtext, b longblob);
                INSERT INTO @T (id) SELECT a.n * 100 + b.n * 10 + c.n FROM d a, d b, d c;
                UPDATE @T SET v = REPEAT('é', 10000) WHERE id = 0;
                INSERT INTO @T VALUES (1000, CONCAT(REPEAT('a', 9999), '😀', 'b'), REPEAT(X'AB', 6000));
                """);

            var body = await env.LoadAsync(table);

            Assert.True(body.GetProperty("hasMore").GetBoolean());
            Assert.Equal(1000, body.GetProperty("rows").GetArrayLength());
            // Exactly the limit isn't cut.
            Assert.Equal(new string('é', 10000), ValuesOf(body)[0][1]);
            Assert.Equal(JsonValueKind.Null, body.GetProperty("rows")[0].GetProperty("cut").ValueKind);

            var last = await env.LoadAsync(table, "id = 1000");
            // Not between the two halves of the emoji.
            Assert.Equal(new string('a', 9999), ValuesOf(last)[0][1]);
            Assert.Equal(10000, ValuesOf(last)[0][2]!.Length);
            Assert.Equal([1, 2], last.GetProperty("rows")[0].GetProperty("cut").EnumerateArray().Select(i => i.GetInt32()));
        }

        [Theory]
        [InlineData("v = 'a;b'", 1)]
        [InlineData("v LIKE '%b%' -- a comment at the end", 2)]
        [InlineData("id > 1 # another kind", 2)]
        [InlineData("/* first */ (id = 1 OR id = 3)", 2)]
        [InlineData("v = 'it''s'", 1)]
        public async Task A_filter_narrows_the_rows(string filter, int rows)
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v varchar(10)); INSERT INTO @T VALUES (1, 'a;b'), (2, 'b'), (3, 'it''s');");

            Assert.Equal(rows, (await env.LoadAsync(table, filter)).GetProperty("rows").GetArrayLength());
        }

        [Theory]
        [InlineData("id = 1; DELETE FROM d", "The filter must be one condition, without a semicolon.")]
        [InlineData("id = 1) OR (1 = 1", "The filter's brackets don't match, or a quote or a comment in it isn't closed.")]
        [InlineData("id = 1) UNION SELECT 1, 2, 3 -- ", "The filter's brackets don't match, or a quote or a comment in it isn't closed.")]
        [InlineData("/*!50000 1 = 1 */", "The filter can't have an executable comment (/*! … */), which can hide SQL of another kind.")]
        [InlineData("delimiter = 1", "The filter can't have a DELIMITER line.")]
        [InlineData("-- nothing", "The filter is only a comment. Write a condition, or leave the filter empty.")]
        [InlineData("nope = 1", "Error 1054 (42S22): Unknown column 'nope' in ")]
        public async Task A_filter_cannot_be_anything_else(string filter, string message)
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v varchar(10)); INSERT INTO @T VALUES (1, 'a');");

            Assert.StartsWith(message, await (await env.RowsAsync(table, filter).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
        }

        // The load is a read-only transaction: a function that writes is refused, also for a table that can't roll back. (MySQL lets
        // this function be made because the fixture runs without a binary log, --skip-log-bin; with one it is error 1418.)
        [Fact]
        public async Task A_filter_cannot_write()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int PRIMARY KEY); INSERT INTO @T VALUES (1);
                CREATE TABLE written (x int) ENGINE=MyISAM;
                CREATE FUNCTION writes() RETURNS int MODIFIES SQL DATA BEGIN INSERT INTO written VALUES (1); RETURN 1; END;
                """);

            Assert.StartsWith("Error 1792 (25006): ", await (await env.RowsAsync(table, "writes() = 1").ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());

            Assert.Equal("", await DumpAsync("written"));
        }

        // ---- Values ----

        // Every kind of column: inserted, shown, changed with the shown values as the old ones, set to NULL, deleted. Each step's
        // review script, run by the app on a twin table, must leave the same. In the server's own sql_mode ("+"), and in those that
        // change how SQL is read, what is sent back, or what is refused.
        [Theory]
        [InlineData("+")]
        [InlineData("+NO_BACKSLASH_ESCAPES")]
        [InlineData("+PAD_CHAR_TO_FULL_LENGTH")]
        [InlineData("ANSI")]
        [InlineData("")]
        public async Task A_value_is_saved_as_typed_and_the_script_does_the_same(string mode)
        {
            await using var restore = await GlobalAsync("sql_mode",
                mode.StartsWith('+') ? $"{await _fixture.TextAsync("SELECT @@GLOBAL.sql_mode")},{mode[1..]}".TrimEnd(',') : mode);
            await using var env = await NewEnvAsync();
            // Its own mode, so that the enum's last member is e\f in every one.
            const string Create = """
                SET SESSION sql_mode = '';
                CREATE TABLE @T (id int PRIMARY KEY, c varchar(50) CHARACTER SET utf8mb4, l varchar(50) CHARACTER SET latin1, ch char(5),
                    e enum('a','B','c''d','e\\f'), st set('x','y','z'), i int, u bigint unsigned, de decimal(10,2), f float, d double,
                    b bit(8), y year, dt date, tm datetime(3), ts timestamp(6) NULL, t time(2), j json);
                """;
            var applied = await NewTableAsync(Create);
            var scripted = await NewTableAsync(Create);
            const string Odd = "a\0b\\c'd\"e\r\nf\u2028g😀`h\u001a";
            (string Column, string Typed, string Shown)[] first =
            [
                ("c", Odd, Odd), ("l", "Größe ¤\\", "Größe ¤\\"), ("ch", "ab", mode == "+PAD_CHAR_TO_FULL_LENGTH" ? "ab   " : "ab"), ("e", "c'd", "c'd"), ("st", "z,x", "x,z"),
                ("i", "-012", "-12"), ("u", "18446744073709551615", "18446744073709551615"), ("de", "-1.5", "-1.50"), ("f", "0.12345679", "0.12345679"),
                ("d", "0.30000000000000004", "0.30000000000000004"), ("b", "255", "255"), ("y", "0000", "0"), ("dt", "2026-01-05", "2026-01-05"),
                ("tm", "2026-01-05 10:00:00.780", "2026-01-05 10:00:00.78"), ("ts", "2026-06-01 12:00:00.000001", "2026-06-01 12:00:00.000001"),
                ("t", "-838:59:59", "-838:59:59"), ("j", "{\"a\": [1, 2]}", "{\"a\": [1, 2]}"),
            ];
            (string Column, string Typed)[] second =
            [
                ("c", "Ā \\'x "), ("l", ""), ("ch", "a"), ("e", "e\\f"), ("st", ""), ("i", "7"), ("u", "0"), ("de", "99999999.99"), ("f", "1E+20"), ("d", "5E-324"),
                ("b", "0"), ("y", "1901"), ("dt", "1000-01-01"), ("tm", "9999-12-31 23:59:59.999"), ("ts", "1970-01-01 00:00:01"), ("t", "838:59:59"), ("j", "[]"),
            ];

            async Task BothAsync(object change)
            {
                await env.SaveAsync(applied, [change]);
                await env.RunAsync(await env.ScriptAsync(scripted, [change]));
                Assert.Equal(await DumpAsync(applied), await DumpAsync(scripted));
            }

            await BothAsync(Insert([Cell("id", "1"), .. first.Select(v => Cell(v.Column, v.Typed))]));
            var shown = ValuesOf(await env.LoadAsync(applied)).Single()[1..];
            Assert.Equal(first.Select(v => v.Shown), shown);
            await BothAsync(Update(["1"], second.Select((v, i) => Cell(v.Column, v.Typed, shown[i])).ToArray()));
            shown = ValuesOf(await env.LoadAsync(applied)).Single()[1..];
            await BothAsync(Update(["1"], second.Select((v, i) => Cell(v.Column, null, shown[i])).ToArray()));
            await BothAsync(Update(["1"], Cell("c", "z"), Cell("j", "1")));
            await BothAsync(Delete("1"));

            Assert.Equal("", await DumpAsync(applied));
        }

        // What the servers change without an error is refused before anything runs (MySqlEditValueTests has every case).
        [Theory]
        [InlineData("int", "12.5", "a whole number is written in digits, with a minus sign in front when it is negative")]
        [InlineData("decimal(10,2)", "1.234", "decimal keeps 2 decimal places, and the value has more")]
        [InlineData("datetime", "2026-01-05 10:00:00.6", "datetime keeps whole seconds, and the value has a fraction of a second")]
        [InlineData("enum('a','b')", "2", "it isn't one of the column's values, written exactly as they are defined")]
        [InlineData("decimal(65,0)", "1000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000", "it has more digits than decimal has room for")]
        [InlineData("char(5)", "ab ", "char keeps no blanks at the end of a value")]
        [InlineData("varchar(3)", "abc ", "varchar would cut the white space at its end, because the value is too long")]
        public async Task A_value_the_server_would_change_is_refused(string type, string typed, string problem)
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync($"CREATE TABLE @T (id int PRIMARY KEY, v {type})");

            Assert.Equal($"Change 1: the value for \"v\" can't be saved as it was typed: {problem}.", await env.RefuseAsync(table, Insert(Cell("id", "1"), Cell("v", typed))));
        }

        // MySQL's json keeps other numbers and one member of two; MariaDB's is a text and keeps all.
        [Theory]
        [InlineData("[12345678901234567890123]")]
        [InlineData("{\"a\": 1, \"a\": 2}")]
        public async Task Json_that_would_lose_something_is_refused(string json)
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v json)");
            object[] changes = [Insert(Cell("id", "1"), Cell("v", json))];

            if (_fixture.IsMariaDb)
            {
                await env.SaveAsync(table, changes);
                Assert.Equal(json, ValuesOf(await env.LoadAsync(table)).Single()[1]);
            }
            else
            {
                Assert.Contains("can't be saved as it was typed", await env.RefuseAsync(table, changes));
            }
        }

        // MySQL doesn't carry out an UPDATE that changes a json only from 1 to 1.0, and reports no error.
        [Fact]
        public async Task Json_that_MySQL_would_not_save_is_refused()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v json, n int); INSERT INTO @T VALUES (1, '{\"a\": 1}', 0);");
            var change = Update(["1"], Cell("v", "{\"a\": 1.0}", "{\"a\": 1}"));

            if (_fixture.IsMariaDb)
            {
                await env.SaveAsync(table, [change]);
            }
            else
            {
                Assert.StartsWith("Change 1: MySQL would not save the new value for \"v\"", await env.RefuseAsync(table, change));
                // Together with another change of the row it is saved.
                await env.SaveAsync(table, [Update(["1"], Cell("v", "{\"a\": 1.0}", "{\"a\": 1}"), Cell("n", "1", "0"))]);
            }

            Assert.Equal("{\"a\": 1.0}", ValuesOf(await env.LoadAsync(table)).Single()[1]);
        }

        // MariaDB's mode that reads '' as NULL.
        [Fact]
        public async Task An_empty_text_is_not_NULL_in_any_mode()
        {
            if (!_fixture.IsMariaDb)
            {
                return;
            }
            await using var restore = await GlobalAsync("sql_mode", "STRICT_TRANS_TABLES,EMPTY_STRING_IS_NULL");
            await using var env = await NewEnvAsync();
            const string Create = "SET SESSION sql_mode = ''; CREATE TABLE @T (id int PRIMARY KEY, v varchar(5), w varchar(5)); INSERT INTO @T VALUES (1, 'a', '');";
            var (applied, scripted) = (await NewTableAsync(Create), await NewTableAsync(Create));
            object[] changes = [Update(["1"], Cell("v", "", "a"), Cell("w", "b", ""))];

            await env.SaveAsync(applied, changes);
            await env.RunAsync(await env.ScriptAsync(scripted, changes));

            Assert.Equal("1 | '' | '62'\n", await DumpAsync(applied));
            Assert.Equal(await DumpAsync(applied), await DumpAsync(scripted));
        }

        // What only the server can tell is its error, also when its sql_mode isn't strict, and everything is undone.
        [Theory]
        [InlineData("v", "toolong", "Error 1406 (22001): Data too long for column 'v'")]
        [InlineData("l", "😀", "Error 1366 (")]
        [InlineData("i", "3000000000", "Error 1264 (22003): Out of range value for column 'i'")]
        [InlineData("id", "1", "Error 1062 (23000): Duplicate entry '1' for key")]
        public async Task What_the_server_refuses_undoes_everything(string column, string value, string message)
        {
            await using var restore = await GlobalAsync("sql_mode", "");
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v varchar(5), l varchar(5) CHARACTER SET latin1, i int); INSERT INTO @T (id, v) VALUES (1, 'a');");

            var changes = new[] { Update(["1"], Cell("v", "b", "a")), column == "id" ? Insert(Cell("id", value)) : Insert(Cell("id", "2"), Cell(column, value)) };

            Assert.StartsWith(message, await env.FailAsync(table, 1, changes));
        }

        // ---- Finding the row ----

        // By its exact key, never by one that reads or rounds the same. The keys as SQL, and the one to change as it is shown.
        [Theory]
        [InlineData("varchar(10) COLLATE utf8mb4_bin", "'a'|'A'|'á'", "A")]
        [InlineData("char(3) CHARACTER SET latin1", "'x'|'ÿ'", "ÿ")]
        [InlineData("enum('a','B')", "'a'|'B'", "B")]
        [InlineData("decimal(10,2)", "1|1.01", "1.00")]
        [InlineData("float", "0.1|0.12345679", "0.12345679")]
        [InlineData("double", "0.3|0.30000000000000004", "0.30000000000000004")]
        [InlineData("datetime(6)", "'2026-01-01'|'2026-01-01 00:00:00.000001'", "2026-01-01 00:00:00.000001")]
        [InlineData("timestamp(3)", "'2026-01-01'|'2026-01-01 00:00:00.5'", "2026-01-01 00:00:00.5")]
        [InlineData("time(1)", "'-00:00:01.5'|'00:00:01.5'", "-00:00:01.5")]
        [InlineData("bit(4)", "1|15", "15")]
        [InlineData("year", "0|2000", "0")]
        [InlineData("bigint unsigned", "18446744073709551614|18446744073709551615", "18446744073709551614")]
        [InlineData("varbinary(4)", "X'00'|X'0000'", "0x00")]
        // The server's own mode has NO_ZERO_DATE on MySQL.
        [InlineData("date", "'0000-00-00'|'2026-00-00'|'2026-01-01'", "2026-00-00")]
        public async Task The_row_with_exactly_this_key_is_changed(string type, string keys, string key)
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync($"SET SESSION sql_mode = '', time_zone = '+00:00'; CREATE TABLE @T (k {type} NOT NULL PRIMARY KEY, v int); "
                + $"INSERT INTO @T VALUES {string.Join(", ", keys.Split('|').Select(k => $"({k}, 0)"))};");
            var shown = ValuesOf(await env.LoadAsync(table)).Select(row => row[0]).ToList();
            Assert.Contains(key, shown);

            await env.SaveAsync(table, [Update([key], Cell("v", "1", "0"))]);

            Assert.Equal(shown.Select(k => k == key ? "1" : "0"), ValuesOf(await env.LoadAsync(table)).Select(row => row[1]));
        }

        // Also a change the column's collation or the grid's six digits of a float don't show. The json case needs the fixture's
        // --skip-log-bin: with a binary log MySQL doesn't carry out the other user's UPDATE from 1 to 1.0 either.
        [Theory]
        [InlineData("varchar(10) COLLATE utf8mb4_general_ci", "'a'", "'A'")]
        [InlineData("varchar(10)", "'a'", "'a '")]
        [InlineData("varchar(10) CHARACTER SET latin1", "'e'", "'é'")]
        [InlineData("float", "0.1", "0.10000001")]
        [InlineData("json", "'{\"a\": 1}'", "'{\"a\": 1.0}'")]
        [InlineData("datetime(6)", "'2026-01-01'", "'2026-01-01 00:00:00.000001'")]
        [InlineData("int", "1", "NULL")]
        [InlineData("int", "NULL", "0")]
        public async Task Somebody_elses_change_is_never_overwritten(string type, string loaded, string theirs)
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync($"CREATE TABLE @T (id int PRIMARY KEY, v {type} NULL); INSERT INTO @T VALUES (1, {loaded});");
            var shown = ValuesOf(await env.LoadAsync(table)).Single()[1];
            await ExecAsync($"UPDATE {table} SET v = {theirs}");

            Assert.Equal(RowChanged, await env.FailAsync(table, 0, [Update(["1"], Cell("v", null, shown))]));
        }

        [Fact]
        public async Task A_change_that_is_being_made_is_waited_for_and_not_overwritten()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 0);");
            await using var other = Root(Database);
            await other.OpenAsync();
            await ExecAsync(other, $"START TRANSACTION; UPDATE {table} SET v = 9 WHERE id = 1");

            var apply = env.ApplyAsync(table, [Update(["1"], Cell("v", "1", "0"))]);
            var deadline = DateTime.UtcNow + WaitTimeout;
            while (await _fixture.ScalarAsync("SELECT COUNT(*) FROM information_schema.INNODB_TRX WHERE trx_state = 'LOCK WAIT'") == 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "The change never waited for the lock.");
                await Task.Delay(100);
            }
            await ExecAsync(other, "COMMIT");

            var body = await (await apply.ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.False(body.GetProperty("applied").GetBoolean());
            Assert.Equal(RowChanged, body.GetProperty("error").GetString());
            Assert.Equal("1 | 9\n", await DumpAsync(table));
        }

        [Fact]
        public async Task Deletes_run_first_then_updates_then_inserts()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 1), (2, 2);");

            await env.SaveAsync(table, [Insert(Cell("id", "2"), Cell("v", "9")), Update(["2"], Cell("id", "1", "2")), Delete("1")]);

            Assert.Equal("1 | 2\n2 | 9\n", await DumpAsync(table));
        }

        // ---- Undoing, and what can't be undone ----

        // The server says so with a warning (1196) for the ROLLBACK.
        [Fact]
        public async Task A_triggers_write_to_a_table_that_cannot_roll_back_is_reported()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 0), (2, 0);
                CREATE TABLE written (x int) ENGINE=MyISAM;
                CREATE TRIGGER tr BEFORE UPDATE ON @T FOR EACH ROW INSERT INTO written VALUES (NEW.v);
                """);

            var error = await env.FailAsync(table, 1, [Update(["1"], Cell("v", "1", "0")), Update(["2"], Cell("v", "1", "9"))]);

            Assert.Equal("The row was changed or deleted since it was loaded.\nNothing was saved in this table, but a trigger also wrote to a table that can't roll back, and what it wrote there stays.", error);
            Assert.Equal("1\n", await DumpAsync("written"));
        }

        [Fact]
        public async Task A_session_that_ends_during_a_change_saves_nothing()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 0);
                CREATE TRIGGER tr BEFORE INSERT ON @T FOR EACH ROW KILL CONNECTION_ID();
                """);

            await env.FailAsync(table, 1, [Update(["1"], Cell("v", "1", "0")), Insert(Cell("id", "2"))]);

            // The next request has a working connection.
            await env.SaveAsync(table, [Update(["1"], Cell("v", "2", "0"))]);
        }

        // The server does the COMMIT, and its answer gets lost. Below the API, because the app's own connections use TLS when the server
        // has it, and the proxy must read the COMMIT.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_commit_without_an_answer_may_have_saved_everything(bool closes)
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 0);");
            using var proxy = new MySqlCommitProxy(_fixture.Host, _fixture.Port, closes);
            await using var source = new MySqlDataSourceBuilder(new MySqlConnectionStringBuilder
            {
                Server = "127.0.0.1", Port = (uint)proxy.Port, UserID = MySqlServerFixture.RootUser, Password = MySqlServerFixture.RootPassword, Database = Database,
                SslMode = MySqlSslMode.None, AllowPublicKeyRetrieval = true, AllowZeroDateTime = true, TreatTinyAsBoolean = false, GuidFormat = MySqlGuidFormat.None
            }.ConnectionString).Build();
            await using var connection = await source.OpenConnectionAsync();
            var editor = new MySqlTableEditor(connection, MySqlServerInfo.Parse(connection.ServerVersion));

            var failure = await Assert.ThrowsAsync<TableChangeFailedException>(() => editor.Apply(Database, table,
                [new TableChange { Kind = TableChangeKind.Update, Key = ["1"], Cells = [new CellChange { Column = "v", Value = "1", Original = "0" }] }])
                .WaitAsync(WaitTimeout));

            Assert.True(failure.MayBeSaved);
            Assert.Null(failure.ChangeIndex);
            Assert.Equal(MySqlTableEditor.NotConfirmed, failure.Message);
            Assert.Equal("1 | 1\n", await DumpAsync(table));
        }

        // The request ends just after the last change was made: MySQL's warning that utf8mb3 is old (the check of the loaded text names
        // it) arrives with that statement's answer. MariaDB has no such warning, and the code is the same.
        [Fact]
        public async Task A_request_cancelled_before_the_commit_saves_nothing()
        {
            if (_fixture.IsMariaDb)
            {
                return;
            }
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v varchar(5) CHARACTER SET utf8mb3); INSERT INTO @T VALUES (1, 'a');");
            await using var connection = Root(Database);
            await connection.OpenAsync();
            using var cancelled = new CancellationTokenSource();
            connection.InfoMessage += (_, _) => cancelled.Cancel();
            var editor = new MySqlTableEditor(connection, MySqlServerInfo.Parse(connection.ServerVersion));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => editor.Apply(Database, table,
                [new TableChange { Kind = TableChangeKind.Update, Key = ["1"], Cells = [new CellChange { Column = "v", Value = "b", Original = "a" }] }], cancelled.Token));

            Assert.True(cancelled.IsCancellationRequested);
            Assert.Equal("a", ValuesOf(await env.LoadAsync(table)).Single()[1]);
        }

        // Found rows count, not changed ones, and a trigger's own changes don't.
        [Fact]
        public async Task An_update_to_the_same_value_and_a_trigger_do_not_confuse_the_count()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 0), (2, 0);
                CREATE TABLE others (x int); INSERT INTO others VALUES (1), (2), (3);
                CREATE TRIGGER tr AFTER DELETE ON @T FOR EACH ROW UPDATE others SET x = x + 1;
                """);

            await env.SaveAsync(table, [Delete("1"), Update(["2"], Cell("v", "0", "0"))]);

            Assert.Equal("2 | 0\n", await DumpAsync(table));
        }

        // What the script's first lines say: it commits the rest, and leaves the row somebody else changed alone.
        [Fact]
        public async Task The_script_does_not_check_row_counts_and_says_so()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 0), (2, 0);");
            var script = await env.ScriptAsync(table, [Update(["1"], Cell("v", "5", "0")), Update(["2"], Cell("v", "5", "0"))]);
            await ExecAsync($"UPDATE {table} SET v = 9 WHERE id = 2");

            await env.RunAsync(script);

            Assert.Contains("-- A MySQL script can't check a statement's row count, so this one doesn't: it commits all the same.\n", script);
            Assert.Equal("1 | 5\n2 | 9\n", await DumpAsync(table));
        }

        // ---- Time zones ----

        // Apply and the script run in the session's own time zone, so that NOW() in a datetime default, in ON UPDATE and in a
        // trigger is the server's local time. Only a statement that writes or compares a timestamp runs in UTC. The two moments
        // in the table are both 02:30 in Berlin, the hour that comes twice when summer time ends.
        [Fact]
        public async Task Only_a_statement_with_a_timestamp_runs_in_UTC_and_the_script_does_the_same()
        {
            // A zone with daylight saving time that is never UTC, if the server has the zone tables; else a fixed offset.
            var zone = await _fixture.TextAsync("SELECT CONVERT_TZ('2026-01-01', '+00:00', 'Europe/Berlin')") == "" ? "+05:00" : "Europe/Berlin";
            await using var restore = await GlobalAsync("time_zone", zone);
            // A new user, so that no pooled connection keeps the old zone.
            await using var env = await NewEnvAsync(asNewUser: true);
            const string Create = """
                SET time_zone = '+00:00';
                CREATE TABLE @T (id int PRIMARY KEY, v int, ts timestamp NULL, made datetime DEFAULT CURRENT_TIMESTAMP,
                    changed datetime NULL ON UPDATE CURRENT_TIMESTAMP);
                CREATE TABLE @T_log (n int AUTO_INCREMENT PRIMARY KEY, id int, at datetime);
                INSERT INTO @T VALUES (1, 0, NULL, '2000-01-01', NULL), (2, 0, '2026-10-25 01:30:00', '2000-01-01', NULL),
                    (3, 0, '2026-10-25 00:30:00', '2000-01-01', NULL);
                CREATE TRIGGER @T_ai AFTER INSERT ON @T FOR EACH ROW INSERT INTO @T_log (id, at) VALUES (NEW.id, NOW());
                CREATE TRIGGER @T_au AFTER UPDATE ON @T FOR EACH ROW INSERT INTO @T_log (id, at) VALUES (NEW.id, NOW());
                """;
            var applied = await NewTableAsync(Create);
            var scripted = await NewTableAsync(Create);
            await ExecAsync($"GRANT SELECT, INSERT, UPDATE ON {applied} TO '{env.User}'@'%'; GRANT SELECT, INSERT, UPDATE ON {scripted} TO '{env.User}'@'%';"
                + $"GRANT SELECT, INSERT ON {scripted}_log TO '{env.User}'@'%';");
            // The tab shows timestamps in UTC all the same.
            Assert.Equal(["2026-10-25 01:30:00", "2026-10-25 00:30:00"], ValuesOf(await env.LoadAsync(applied, "ts IS NOT NULL")).Select(row => row[2]));
            object[] changes =
            [
                Update(["2"], Cell("ts", "2026-10-25 00:45:00", "2026-10-25 01:30:00")),
                Update(["1"], Cell("v", "1", "0")),
                Insert(Cell("id", "4"), Cell("ts", "2026-10-25 01:30:00")),
                Insert(Cell("id", "5")),
            ];

            await env.SaveAsync(applied, changes);
            // The last line shows that the script leaves the session in the zone it found.
            await env.RunAsync(await env.ScriptAsync(scripted, changes) + $"\nINSERT INTO {scripted}_log (id, at) VALUES (0, NOW());");

            // What a datetime holds: the zone's local time, or UTC. UTC in the statements with a timestamp is the known limit.
            string Which(string column) => $"CASE WHEN {column} IS NULL THEN '-' WHEN {column} = '2000-01-01' THEN 'old'"
                + $" WHEN ABS(TIMESTAMPDIFF(SECOND, {column}, CONVERT_TZ(UTC_TIMESTAMP(), '+00:00', '{zone}'))) < 600 THEN 'local'"
                + $" WHEN ABS(TIMESTAMPDIFF(SECOND, {column}, UTC_TIMESTAMP())) < 600 THEN 'UTC' ELSE CAST({column} AS CHAR) END";
            string Rows(string table) => $"SELECT CONCAT_WS(' | ', id, IFNULL(v, '-'), IFNULL(CAST(ts AS CHAR), '-'), {Which("made")}, {Which("changed")}) FROM {table} ORDER BY id";
            string Log(string table) => $"SELECT CONCAT_WS(' | ', id, {Which("at")}) FROM {table}_log ORDER BY n";
            const string ExpectedRows = "1 | 1 | - | old | local\n2 | 0 | 2026-10-25 00:45:00 | old | UTC\n3 | 0 | 2026-10-25 00:30:00 | old | -\n"
                + "4 | - | 2026-10-25 01:30:00 | UTC | -\n5 | - | - | local | -\n";
            const string ExpectedLog = "2 | UTC\n1 | local\n4 | UTC\n5 | local\n";
            Assert.Equal(ExpectedRows, await LinesAsync(Rows(applied)));
            Assert.Equal(ExpectedLog, await LinesAsync(Log(applied)));
            Assert.Equal(ExpectedRows, await LinesAsync(Rows(scripted)));
            Assert.Equal(ExpectedLog + "0 | local\n", await LinesAsync(Log(scripted)));
        }

        // Switching the zone is a command: only where the next statement needs the other one. Counted by the server, below the
        // API, on a session of the test's own.
        [Fact]
        public async Task The_zone_is_switched_only_where_the_next_statement_needs_the_other_one()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, ts timestamp NULL)");
            await using var connection = Root(Database);
            await connection.OpenAsync();
            var editor = new MySqlTableEditor(connection, MySqlServerInfo.Parse(connection.ServerVersion));
            var id = 0;

            async Task<long> QuestionsAsync()
            {
                await using var command = new MySqlCommand("SHOW SESSION STATUS LIKE 'Questions'", connection);
                await using var reader = await command.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                return long.Parse(reader.GetString(1), CultureInfo.InvariantCulture);
            }

            // Four inserts, with a timestamp where the pattern has a t: how many commands the apply took.
            async Task<long> CommandsAsync(string pattern)
            {
                var changes = pattern.Select(c => new TableChange
                {
                    Kind = TableChangeKind.Insert,
                    Cells = [new CellChange { Column = "id", Value = (++id).ToString(CultureInfo.InvariantCulture) },
                        new CellChange { Column = "ts", Value = c == 't' ? "2026-01-01 00:00:00" : null }]
                }).ToList();
                var before = await QuestionsAsync();
                Assert.Equal(pattern.Length, await editor.Apply(Database, table, changes));
                return await QuestionsAsync() - before;
            }

            var none = await CommandsAsync("----");

            // Once to UTC and never back.
            Assert.Equal(none + 1, await CommandsAsync("tttt"));
            Assert.Equal(none + 1, await CommandsAsync("--tt"));
            // To UTC and back, twice.
            Assert.Equal(none + 4, await CommandsAsync("t-t-"));
        }

        // The script is also run by hand, in a session that stays. Stopped in a statement in UTC and run again, it must still
        // know the session's own zone. (The app's Run takes a new session each time.)
        [Fact]
        public async Task The_script_run_again_after_it_stopped_puts_the_sessions_own_zone_back()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, ts timestamp NULL); INSERT INTO @T VALUES (1, NULL);");
            var script = await env.ScriptAsync(table, [Insert(Cell("id", "1"), Cell("ts", "2026-01-01 00:00:00"))]);
            await using var connection = Root(Database);
            await connection.OpenAsync();
            await ExecAsync(connection, "SET time_zone = '+05:00'");

            async Task<string> SessionAsync()
            {
                await using var command = new MySqlCommand("SELECT CONCAT(@@SESSION.time_zone, ' ', IFNULL(@mdbnav_time_zone, '-'))", connection);
                return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture)!;
            }

            var error = await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(connection, script));
            Assert.Equal(MySqlErrorCode.DuplicateKeyEntry, error.ErrorCode);
            Assert.Equal("+00:00 +05:00", await SessionAsync());
            await ExecAsync(connection, $"ROLLBACK; DELETE FROM {table};");

            await ExecAsync(connection, script);

            Assert.Equal("+05:00 -", await SessionAsync());
            Assert.Equal("1 | 2026-1-1 0:0:0 0\n", await DumpAsync(table));
        }

        // ---- double(M,D), NULL, dates that don't exist ----

        // The server rounds a double(M,D) on its own: 1.61 is stored as 1.6099999999999999 and sent as 1.61, which isn't
        // equal to it as a double. By key the whole table is read, the other row too, in double(255,30) a huge one: nothing in
        // that may be an error in the strict mode of an apply.
        [Theory]
        [InlineData("double(10,2)", "1.61")]
        [InlineData("double(10,2)", "3.47")]
        [InlineData("double(10,2)", "-1.61")]
        [InlineData("double(10,2)", "0")]
        [InlineData("double(20,10)", "1.769")]
        [InlineData("double(30,2)", "1E+25")]
        [InlineData("double(255,30)", "1E+40")]
        [InlineData("double(255,30)", "1.61")]
        [InlineData("double(255,30)", "-1E+200")]
        [InlineData("double(30,15)", "5.903547885317146")]
        public async Task A_double_with_fixed_decimals_is_found(string type, string value)
        {
            await using var env = await NewEnvAsync();
            var create = $"CREATE TABLE @T (id int PRIMARY KEY, v {type}); INSERT INTO @T VALUES (1, {value});";
            var other = type == "double(255,30)" ? "1e200" : "2";
            var createKeyed = $"CREATE TABLE @T (k {type} NOT NULL PRIMARY KEY, v int); INSERT INTO @T VALUES ({value}, 0), ({other}, 0);";
            var (applied, scripted) = (await NewTableAsync(create), await NewTableAsync(create));
            var (keyed, keyedScripted) = (await NewTableAsync(createKeyed), await NewTableAsync(createKeyed));
            var shown = ValuesOf(await env.LoadAsync(applied)).Single()[1];
            Assert.Equal(value, shown);

            object[] changes = [Update(["1"], Cell("v", "7.5", shown))];
            await env.SaveAsync(applied, changes);
            await env.RunAsync(await env.ScriptAsync(scripted, changes));
            Assert.Equal("7.5", ValuesOf(await env.LoadAsync(applied)).Single()[1]);
            Assert.Equal(await DumpAsync(applied), await DumpAsync(scripted));

            object[] byKey = [Update([value], Cell("v", "1", "0"))];
            await env.SaveAsync(keyed, byKey);
            await env.RunAsync(await env.ScriptAsync(keyedScripted, byKey));
            Assert.Equal(["0", "1"], ValuesOf(await env.LoadAsync(keyed)).OrderBy(row => row[0] == value).Select(row => row[1]));
            Assert.Equal(await DumpAsync(keyed), await DumpAsync(keyedScripted));
            await env.SaveAsync(keyed, [Delete(value)]);
            await env.RunAsync(await env.ScriptAsync(keyedScripted, [Delete(value)]));
            Assert.Equal(["0"], ValuesOf(await env.LoadAsync(keyed)).Select(row => row[1]));
            Assert.Equal(await DumpAsync(keyed), await DumpAsync(keyedScripted));

            // Somebody else's change is still seen.
            await ExecAsync($"UPDATE {applied} SET v = 7.51");
            Assert.Equal(RowChanged, await env.FailAsync(applied, 0, [Update(["1"], Cell("v", "8", "7.5"))]));
        }

        // The driver reads the text 181676157964160400.00 as 181676157964160416, the number of the other row here.
        [Fact]
        public async Task Two_neighbouring_large_doubles_are_two_keys()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (k double(20,2) PRIMARY KEY, v int); INSERT INTO @T VALUES (181676157964160384, 1), (181676157964160416, 2);");
            var rows = ValuesOf(await env.LoadAsync(table));
            Assert.Equal(["1.816761579641604E+17", "1.8167615796416042E+17"], rows.Select(row => row[0]));

            await env.SaveAsync(table, [Update([rows[0][0]!], Cell("v", "10", "1"))]);
            Assert.Equal(["10", "2"], ValuesOf(await env.LoadAsync(table)).Select(row => row[1]));
            await env.SaveAsync(table, [Delete(rows[1][0]!)]);
            Assert.Equal(["10"], ValuesOf(await env.LoadAsync(table)).Select(row => row[1]));
        }

        // The server writes the text of a double(M,D) from its binary value. These two doubles are neighbours, shown as ...146
        // and ...145, and rounding the shortest text of the second (as a cast to a decimal does) gives ...146.
        [Fact]
        public async Task Somebody_elses_neighbouring_double_is_never_overwritten()
        {
            const string Loaded = "5.903547885317146";
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v double(30,15)); INSERT INTO @T VALUES (1, 5.9035478853171455E0);");
            var keyed = await NewTableAsync("CREATE TABLE @T (k double(30,15) PRIMARY KEY, v int); INSERT INTO @T VALUES (5.9035478853171455E0, 0);");
            Assert.Equal(Loaded, ValuesOf(await env.LoadAsync(table)).Single()[1]);
            Assert.Equal(Loaded, ValuesOf(await env.LoadAsync(keyed)).Single()[0]);

            await ExecAsync($"UPDATE {table} SET v = 5.903547885317145E0; UPDATE {keyed} SET k = 5.903547885317145E0;");
            Assert.Equal("5.903547885317145", ValuesOf(await env.LoadAsync(table)).Single()[1]);

            Assert.Equal(RowChanged, await env.FailAsync(table, 0, [Update(["1"], Cell("v", "7.5", Loaded))]));
            Assert.Equal(RowChanged, await env.FailAsync(keyed, 0, [Update([Loaded], Cell("v", "1", "0"))]));
            Assert.Equal(RowChanged, await env.FailAsync(keyed, 0, [Delete(Loaded)]));
        }

        // MariaDB saves the current time for a NULL in a timestamp, and the next number in an auto-increment column.
        [Fact]
        public async Task NULL_is_refused_where_the_column_does_not_allow_it()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int AUTO_INCREMENT PRIMARY KEY, ts timestamp NOT NULL DEFAULT '2020-01-01 00:00:00', n int NOT NULL DEFAULT 5);
                INSERT INTO @T () VALUES ();
                """);
            var shown = ValuesOf(await env.LoadAsync(table)).Single();

            foreach (var (column, change) in new (string, object)[]
            {
                ("ts", Update(["1"], Cell("ts", null, shown[1]))), ("id", Update(["1"], Cell("id", null, "1"))), ("n", Update(["1"], Cell("n", null, "5"))),
                ("id", Insert(Cell("id", null))), ("ts", Insert(Cell("ts", null))), ("n", Insert(Cell("n", null))),
            })
            {
                Assert.Equal($"Change 1: the column \"{column}\" doesn't allow NULL.", await env.RefuseAsync(table, change));
            }

            // A column the insert leaves out is the server's to fill.
            await env.SaveAsync(table, [Insert()]);
            Assert.Equal(["1|5", "2|5"], ValuesOf(await env.LoadAsync(table)).Select(row => row[0] + "|" + row[2]));
        }

        // Stored with ALLOW_INVALID_DATES: comparing them as dates finds nothing, or is error 1292.
        [Theory]
        [InlineData("date", "2026-02-31")]
        [InlineData("datetime", "2026-04-31 10:00:00")]
        public async Task A_row_with_a_date_that_does_not_exist_can_be_changed(string type, string stored)
        {
            await using var env = await NewEnvAsync();
            var create = $"SET SESSION sql_mode = 'ALLOW_INVALID_DATES'; CREATE TABLE @T (k {type} NOT NULL PRIMARY KEY, d {type}, v int); "
                + $"INSERT INTO @T VALUES ('{stored}', '{stored}', 0);";
            var (applied, scripted) = (await NewTableAsync(create), await NewTableAsync(create));
            var shown = ValuesOf(await env.LoadAsync(applied)).Single();
            Assert.Equal(new string?[] { stored, stored, "0" }, shown);
            object[] changes = [Update([stored], Cell("d", type == "date" ? "2026-03-01" : "2026-03-01 10:00:00", stored), Cell("v", "1", "0"))];

            await env.SaveAsync(applied, changes);
            await env.RunAsync(await env.ScriptAsync(scripted, changes));

            Assert.Equal("1", ValuesOf(await env.LoadAsync(applied)).Single()[2]);
            Assert.Equal(await DumpAsync(applied), await DumpAsync(scripted));
        }

        // ---- What can't be changed here ----

        [Theory]
        [InlineData("(id int PRIMARY KEY) ENGINE=MyISAM", "The table's storage engine, MyISAM, can't roll changes back, so its rows can't be changed here: Apply saves all changes or none.")]
        [InlineData("(id int) ENGINE=MEMORY", "The table's storage engine, MEMORY, can't roll changes back, so its rows can't be changed here: Apply saves all changes or none.")]
        [InlineData("(id int)", null)]
        public async Task A_table_without_a_rollback_or_a_key_is_read_only(string definition, string? reason)
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync($"CREATE TABLE @T {definition}; INSERT INTO @T VALUES (1);");

            var body = await env.LoadAsync(table);

            Assert.False(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Equal(reason, body.GetProperty("readOnlyReason").GetString());
            Assert.Single(ValuesOf(body));
            Assert.Equal(reason ?? "The table has no primary key, so its rows can't be changed here.", await env.RefuseAsync(table, Insert(Cell("id", "2"))));
        }

        // sjis has two characters that both reach the app as a backslash; and a key on the first characters of a text can be longer
        // than what is shown.
        [Theory]
        [InlineData("k varchar(10) CHARACTER SET sjis PRIMARY KEY", "X'5C'")]
        [InlineData("k text, PRIMARY KEY (k(100))", "REPEAT('k', 10001)")]
        public async Task Rows_with_a_key_that_cannot_be_written_back_cannot_be_changed(string key, string value)
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync($"CREATE TABLE @T (v int, {key}); INSERT INTO @T (v, k) VALUES (1, {value}), (2, 'a');");

            var body = await env.LoadAsync(table);

            Assert.False(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.StartsWith("One of these rows has a key that can't be told from another one here", body.GetProperty("readOnlyReason").GetString());
            Assert.True((await env.LoadAsync(table, "v = 2")).GetProperty("hasPrimaryKey").GetBoolean());
        }

        [Fact]
        public async Task The_users_rights_decide()
        {
            await using var env = await NewEnvAsync(asNewUser: true);
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 0);");

            await ExecAsync($"GRANT SELECT (v), UPDATE (v) ON {table} TO '{env.User}'@'%'");
            var body = await env.LoadAsync(table);
            Assert.Equal(["v"], NamesOf(body));
            Assert.False(body.GetProperty("hasPrimaryKey").GetBoolean());
            // MariaDB doesn't tell a user with rights on columns only that there is a key at all.
            Assert.Equal(_fixture.IsMariaDb ? null : "The primary key column \"id\" is hidden from this user, so a row can't be told from the others and can't be changed here.",
                body.GetProperty("readOnlyReason").GetString());

            await ExecAsync($"REVOKE UPDATE (v) ON {table} FROM '{env.User}'@'%'; GRANT SELECT ON {table} TO '{env.User}'@'%'");
            Assert.StartsWith("Error 1142 (42000): UPDATE command denied to user", await env.FailAsync(table, 0, [Update(["1"], Cell("v", "1", "0"))]));
        }

        [Fact]
        public async Task A_view_an_unknown_table_and_another_database_are_refused()
        {
            await using var env = await NewEnvAsync();
            await ExecAsync("CREATE VIEW a_view AS SELECT 1 AS id");

            await env.RowsAsync("a_view").ShouldBeAsync(HttpStatusCode.NotFound);
            await env.RowsAsync("no_such_table").ShouldBeAsync(HttpStatusCode.NotFound);
            await env.ApplyAsync("a_view", [Insert(Cell("id", "1"))]).ShouldBeAsync(HttpStatusCode.NotFound);
            await env.Session.Client.PostAsJsonAsync($"/api/tableData/rows/{env.ConnectionId}",
                new { database = Database, schema = MySqlServerFixture.Database, table = "smoke_items" }).ShouldBeAsync(HttpStatusCode.BadRequest);
        }

        // ---- Special columns, names and tables ----

        [Fact]
        public async Task An_insert_without_cells_gets_the_defaults_and_a_0_stays_0()
        {
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int AUTO_INCREMENT PRIMARY KEY, v varchar(5) DEFAULT 'x')");
            object[] changes = [Insert(), Insert(Cell("id", "0"), Cell("v", "zero"))];

            await env.SaveAsync(table, changes);
            Assert.Equal("0 | '7A65726F'\n1 | '78'\n", await DumpAsync(table));

            await ExecAsync($"TRUNCATE {table}");
            await env.RunAsync(await env.ScriptAsync(table, changes));
            Assert.Equal("0 | '7A65726F'\n1 | '78'\n", await DumpAsync(table));
        }

        // The driver looks for @names and the server for backslashes.
        [Fact]
        public async Task Names_that_need_quoting_work()
        {
            const string Table = "t @p0 ?`x";
            await using var env = await NewEnvAsync();
            await ExecAsync("CREATE TABLE `t @p0 ?``x` (`@p0` int PRIMARY KEY, `?` varchar(10), `a``\\b` varchar(10)); INSERT INTO `t @p0 ?``x` VALUES (1, 'v', 'w');");

            await env.SaveAsync(Table, [Update(["1"], Cell("?", "x\\'", "v"), Cell("a`\\b", "@p1", "w"))]);

            Assert.Equal(["1", "x\\'", "@p1"], ValuesOf(await env.LoadAsync(Table)).Single().ToList());
        }

        // The column that MariaDB adds to the key of a table with history is in no list; its uuid and inet6 compare as values.
        [Fact]
        public async Task MariaDBs_own_tables_and_types_can_be_changed()
        {
            if (!_fixture.IsMariaDb)
            {
                return;
            }
            await using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (u uuid, n inet6, v int, PRIMARY KEY (u, n)) WITH SYSTEM VERSIONING;
                INSERT INTO @T VALUES ('123E4567-E89B-12D3-A456-426614174000', '::1', 0), ('123e4567-e89b-12d3-a456-426614174000', '::ffff:1.2.3.4', 0);
                """);
            var body = await env.LoadAsync(table);
            Assert.Equal(["u", "n", "v"], NamesOf(body));

            await env.SaveAsync(table, [Update(ValuesOf(body)[1][..2]!, Cell("v", "1", "0"))]);

            Assert.Equal(["0", "1"], ValuesOf(await env.LoadAsync(table)).Select(row => row[2]));
        }

        // As a new user, so that no pooled connection has another limit.
        [Fact]
        public async Task A_statement_larger_than_the_server_takes_is_refused()
        {
            await using var restore = await GlobalAsync("max_allowed_packet", "65536");
            await using var env = await NewEnvAsync(asNewUser: true);
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, a text, b text)");
            await ExecAsync($"GRANT SELECT, INSERT ON {table} TO '{env.User}'@'%'");

            Assert.Equal("Change 1: the statement would be larger than this server takes in one piece (max_allowed_packet, 65,536 bytes).",
                await env.RefuseAsync(table, Insert(Cell("id", "1"), Cell("a", new string('€', 10_000)), Cell("b", new string('€', 10_000)))));
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlTableDataTestsOnMySql : MySqlTableDataTests
    {
        public MySqlTableDataTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlTableDataTestsOnMariaDb : MySqlTableDataTests
    {
        public MySqlTableDataTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
