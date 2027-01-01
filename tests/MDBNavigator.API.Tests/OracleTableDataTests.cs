using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions.TableData;
using MDBNavigator.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Edit Data on Oracle; mirrors MySqlTableDataTests. Written once, run against Oracle Free and XE. What a change did is always read by another connection (DumpAsync,
    // which shows the bytes the server stored), and always for all rows: a wrong row changed is as bad as a wrong value. Each test has a user of its own, which
    // is its schema, and drops it afterwards, because the schema tests list every schema.
    public abstract class OracleTableDataTests
    {
        private const string UserPassword = "Edit-data-1";
        private const string RowChanged = "The row was changed or deleted since it was loaded. Nothing was saved; reload and try again.";
        private const string Locked = "Another session has locked the row or the table, and didn't let go within 5 seconds. Nothing was saved; try again when it is done.";

        private readonly OracleServerFixture _fixture;

        protected OracleTableDataTests(OracleServerFixture fixture) => _fixture = fixture;

        // ---- Helpers ----

        private sealed record Env(OracleTableDataTests Tests, ApiSession Session, HubListener Hub, string ConnectionId, string User) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                await Hub.DisposeAsync();
                Session.Dispose();
                await Tests.DropUserAsync(User);
            }

            private Task<HttpResponseMessage> PostAsync(string action, object body) => Session.Client.PostAsJsonAsync($"/api/tableData/{action}/{ConnectionId}", body);

            public Task<HttpResponseMessage> RowsAsync(string table, string? filter = null)
                => PostAsync("rows", new { database = User, schema = User, table, filter });

            public Task<HttpResponseMessage> ApplyAsync(string table, object[] changes)
                => PostAsync("apply", new { database = User, schema = User, table, changes });

            public async Task<string> ScriptAsync(string table, object[] changes)
                => (await (await PostAsync("script", new { database = User, schema = User, table, changes }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync())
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

            // Applies, and expects that this change (0-based; null: the commit) fails, that the answer doesn't doubt that nothing was saved, and that this is true.
            public async Task<string> FailAsync(string table, int? failedChange, object[] changes)
            {
                var before = await Tests.DumpAsync(User, table);
                var body = await (await ApplyAsync(table, changes).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.False(body.GetProperty("applied").GetBoolean(), body.ToString());
                Assert.Equal(0, body.GetProperty("rowsAffected").GetInt32());
                Assert.Equal(failedChange?.ToString(CultureInfo.InvariantCulture) ?? "", body.GetProperty("failedChange").ToString());
                Assert.False(body.GetProperty("mayBeSaved").GetBoolean());
                Assert.Equal(before, await Tests.DumpAsync(User, table));
                return body.GetProperty("error").GetString()!;
            }

            // Applies, and expects a 400 before anything was run.
            public async Task<string> RefuseAsync(string table, params object[] changes)
            {
                var before = await Tests.DumpAsync(User, table);
                var message = await (await ApplyAsync(table, changes).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync();
                Assert.Equal(before, await Tests.DumpAsync(User, table));
                return message;
            }

            // The review script, run by the app's own Run, as after "Open as script". Returns the run's error.
            public async Task<string?> RunAsync(string script)
            {
                var executionId = Guid.NewGuid().ToString();
                await Session.Client.PostAsJsonAsync("/api/databaseCommand", new { connectionId = ConnectionId, databaseName = User, cmdQuery = script, executionId })
                    .ShouldBeAsync(HttpStatusCode.Accepted);
                return (await Hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(60))).GetProperty("error").GetString();
            }

            public Task ExecAsync(params string[] statements) => Tests.ExecAsync(User, statements);

            // Creates a table and returns its name; the statements write @T for it.
            public async Task<string> NewTableAsync(params string[] statements)
            {
                var table = $"EDIT_{Guid.NewGuid():N}"[..20].ToUpperInvariant();
                await ExecAsync(statements.Select(statement => statement.Replace("@T", table)).ToArray());
                return table;
            }
        }

        // A new user with an empty schema, and a signed-in tab connected as it.
        private async Task<Env> NewEnvAsync()
        {
            var user = $"EDIT_{Guid.NewGuid():N}"[..16].ToUpperInvariant();
            await ExecAsync(OracleServerFixture.SystemUser,
                $"CREATE USER {user} IDENTIFIED BY \"{UserPassword}\" QUOTA UNLIMITED ON users",
                $"GRANT CREATE SESSION, ALTER SESSION, CREATE TABLE, CREATE VIEW, CREATE MATERIALIZED VIEW, CREATE PROCEDURE, CREATE SEQUENCE, CREATE TRIGGER, CREATE TYPE TO {user}");
            var (session, _, _) = await _fixture.App.NewUserAsync();
            var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(user, UserPassword));
            return new Env(this, session, await session.ListenAsync(), connectionId, user);
        }

        // With its sessions: the app's pool keeps some.
        private Task DropUserAsync(string user) => ExecAsync(OracleServerFixture.SystemUser, $"""
            BEGIN
              FOR attempt IN 1 .. 100 LOOP
                FOR s IN (SELECT sid, serial# AS serial_number FROM v$session WHERE username = '{user}') LOOP
                  BEGIN
                    EXECUTE IMMEDIATE 'ALTER SYSTEM KILL SESSION ''' || s.sid || ',' || s.serial_number || ''' IMMEDIATE';
                  EXCEPTION WHEN OTHERS THEN NULL;
                  END;
                END LOOP;
                BEGIN
                  EXECUTE IMMEDIATE 'DROP USER {user} CASCADE';
                  RETURN;
                EXCEPTION WHEN OTHERS THEN
                  IF attempt = 100 THEN RAISE; END IF;
                  DBMS_SESSION.SLEEP(0.1);
                END;
              END LOOP;
            END;
            """);

        private async Task<OracleConnection> OpenAsync(string user)
        {
            var connection = new OracleConnection(new OracleConnectionStringBuilder
            {
                DataSource = $"{_fixture.Host}:{_fixture.Port}/{_fixture.Service}", UserID = user,
                Password = user == OracleServerFixture.SystemUser ? OracleServerFixture.Password : UserPassword, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        private static async Task ExecAsync(OracleConnection connection, params string[] statements)
        {
            foreach (var statement in statements)
            {
                await using var command = new OracleCommand(statement.Replace("\r\n", "\n"), connection);
                await command.ExecuteNonQueryAsync();
            }
        }

        private async Task ExecAsync(string user, params string[] statements)
        {
            await using var connection = await OpenAsync(user);
            await ExecAsync(connection, statements);
        }

        // The first column of each row.
        private async Task<List<string>> LinesAsync(string user, string sql)
        {
            await using var connection = await OpenAsync(user);
            return await LinesAsync(connection, sql);
        }

        private static async Task<List<string>> LinesAsync(OracleConnection connection, string sql)
        {
            await using var command = new OracleCommand(sql, connection) { InitialLOBFetchSize = -1 };
            await using var reader = await command.ExecuteReaderAsync();
            var lines = new List<string>();
            while (await reader.ReadAsync())
            {
                lines.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
            }
            return lines;
        }

        // All rows, a line each, by what is stored: the bytes of a value (DUMP), the code units of a CLOB, and JSON with its types.
        private async Task<string> DumpAsync(string user, string table)
        {
            await using var connection = await OpenAsync(user);
            var columns = await LinesAsync(connection, $"SELECT data_type || '|' || column_name FROM user_tab_cols WHERE table_name = '{table.Replace("'", "''")}' AND user_generated = 'YES' ORDER BY internal_column_id");
            var select = columns.Select(column =>
                {
                    var name = '"' + column[(column.IndexOf('|') + 1)..] + '"';
                    var type = column[..column.IndexOf('|')];
                    return type is "CLOB" or "NCLOB" ? name : type == "JSON" ? $"JSON_SERIALIZE({name} RETURNING CLOB EXTENDED)"
                        : type == "BOOLEAN" ? $"CASE WHEN {name} THEN 'true' WHEN NOT {name} THEN 'false' END" : type is "BLOB" or "LONG" ? "'-'" : $"DUMP({name}, 1016)";
                });
            await using var command = new OracleCommand($"SELECT {string.Join(", ", select)} FROM \"{table}\"", connection) { InitialLOBFetchSize = -1 };
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join(" | ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "NULL"
                    : string.Concat(reader.GetString(i).Select(c => c is >= ' ' and <= '~' ? c.ToString() : $"<{(int)c:X4}>")))));
            }
            rows.Sort(StringComparer.Ordinal);
            return string.Join('\n', rows);
        }

        private static string?[][] ValuesOf(JsonElement body)
            => body.GetProperty("rows").EnumerateArray()
                .Select(row => row.GetProperty("values").EnumerateArray().Select(v => v.GetString()).ToArray())
                .ToArray();

        private static object Cell(string column, string? value, string? original = null) => new { column, value, original };
        private static object Update(string[] key, params object[] cells) => new { kind = "Update", key, cells };
        private static object Insert(params object[] cells) => new { kind = "Insert", key = (string[]?)null, cells };
        private static object Delete(params string[] key) => new { kind = "Delete", key, cells = Array.Empty<object>() };

        private static TableChange InsertOf(string id) => new() { Kind = TableChangeKind.Insert, Cells = [new CellChange { Column = "ID", Value = id }] };

        // ---- Rows ----

        [Fact]
        public async Task Rows_describe_the_columns()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("""
                CREATE TABLE @T (id NUMBER(19) NOT NULL, code CHAR(2 CHAR) NOT NULL, seen TIMESTAMP(3) WITH LOCAL TIME ZONE, total AS (id * 2), data RAW(4),
                    num NUMBER GENERATED ALWAYS AS IDENTITY, loose NUMBER INVISIBLE DEFAULT 7, name VARCHAR2(5) DEFAULT 'x', long_text LONG, doc NCLOB, PRIMARY KEY (code, id))
                """,
                "INSERT INTO @T (id, code, seen, data) VALUES (2, 'a', TIMESTAMP '2026-01-05 10:00:00.5 +00:00', '00FF')",
                "INSERT INTO @T (id, code) VALUES (1, 'b')", "INSERT INTO @T (id, code) VALUES (1, 'a')");

            var body = await env.LoadAsync(table);

            Assert.True(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("readOnlyReason").ValueKind);
            Assert.False(body.GetProperty("hasMore").GetBoolean());
            Assert.Equal(
                [
                    "ID NUMBER(19) Number 2 False -", "CODE CHAR(2 CHAR) Text 1 False -", "SEEN TIMESTAMP(3) WITH LOCAL TIME ZONE (UTC) DateTime - False -",
                    "TOTAL NUMBER Number - True Generated", "DATA RAW(4) Binary - False Binary", "NUM NUMBER Number - True Identity", "NAME VARCHAR2(5 BYTE) Text - True -",
                    "LONG_TEXT LONG Text - False Unsupported", "DOC NCLOB Text - False -", "LOOSE NUMBER Number - True -",
                ],
                body.GetProperty("columns").EnumerateArray().Select(c => string.Join(' ',
                    new[] { "name", "dataTypeName", "category", "keyPosition", "hasDefault", "readOnly" }
                        .Select(name => c.GetProperty(name)).Select(v => v.ValueKind == JsonValueKind.Null ? "-" : v.ToString()))));
            // In the key's order.
            Assert.Equal(["a 1", "a 2", "b 1"], ValuesOf(body).Select(r => r[1] + r[0]));
            Assert.Equal(["2026-01-05 10:00:00.500", "4", "00FF"], ValuesOf(body)[1][2..5].Select(value => value!));
        }

        [Fact]
        public async Task At_most_a_thousand_rows_come_and_long_values_are_cut()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, c CLOB, n NCLOB, b BLOB)",
                "INSERT INTO @T (id) SELECT level - 1 FROM dual CONNECT BY level <= 1000",
                """
                DECLARE
                  text CLOB; wide NCLOB; bytes BLOB;
                BEGIN
                  DBMS_LOB.CREATETEMPORARY(text, TRUE);
                  FOR i IN 1 .. 10 LOOP text := text || RPAD('a', 1000, 'a'); END LOOP;
                  UPDATE @T SET c = text WHERE id = 0;
                  text := SUBSTR(text, 2); wide := text || UNISTR('\D83D\DE00') || N'b'; text := text || 'aab';
                  DBMS_LOB.CREATETEMPORARY(bytes, TRUE);
                  FOR i IN 1 .. 6 LOOP DBMS_LOB.WRITEAPPEND(bytes, 1000, UTL_RAW.COPIES('AB', 1000)); END LOOP;
                  INSERT INTO @T VALUES (1000, text, wide, bytes);
                  COMMIT;
                END;
                """);

            var body = await env.LoadAsync(table);

            Assert.True(body.GetProperty("hasMore").GetBoolean());
            Assert.Equal(1000, body.GetProperty("rows").GetArrayLength());
            // Exactly the limit isn't cut.
            Assert.Equal(new string('a', 10000), ValuesOf(body)[0][1]);
            Assert.Equal(JsonValueKind.Null, body.GetProperty("rows")[0].GetProperty("cut").ValueKind);

            var last = await env.LoadAsync(table, "id = 1000");
            Assert.Equal(new string('a', 10000), ValuesOf(last)[0][1]);
            // Not between the two halves of the emoji.
            Assert.Equal(new string('a', 9999), ValuesOf(last)[0][2]);
            Assert.Equal(string.Concat(Enumerable.Repeat("AB", 5000)), ValuesOf(last)[0][3]);
            Assert.Equal([1, 2, 3], last.GetProperty("rows")[0].GetProperty("cut").EnumerateArray().Select(i => i.GetInt32()));
        }

        // What isn't edited here is still shown, and a row with it can be changed.
        [Fact]
        public async Task A_row_with_every_other_type_is_shown_and_can_be_changed()
        {
            await using var env = await NewEnvAsync();
            await env.ExecAsync("CREATE TYPE a_point AS OBJECT (x NUMBER)", "CREATE TYPE a_list AS TABLE OF VARCHAR2(10)");
            var table = await env.NewTableAsync("""
                CREATE TABLE @T (id NUMBER PRIMARY KEY, x XMLTYPE, p a_point, l a_list, r ROWID, u UROWID, f BFILE, g LONG, v NUMBER) NESTED TABLE l STORE AS @T_L
                """,
                """
                DECLARE
                  text VARCHAR2(32767) := RPAD('g', 10001, 'g');
                BEGIN
                  INSERT INTO @T VALUES (1, XMLTYPE('<a/>'), a_point(1), a_list('x'), (SELECT rowid FROM dual), (SELECT rowid FROM dual), BFILENAME('NO_DIR', 'x'), text, 0);
                  COMMIT;
                END;
                """);

            var body = await env.LoadAsync(table);

            Assert.Equal(["Unsupported"], body.GetProperty("columns").EnumerateArray().Skip(1).Take(7).Select(c => c.GetProperty("readOnly").GetString()).Distinct());
            var row = ValuesOf(body).Single();
            Assert.Contains("<a/>", row[1]);
            Assert.Equal(new string('g', 10000), row[7]);
            Assert.Equal([7], body.GetProperty("rows")[0].GetProperty("cut").EnumerateArray().Select(i => i.GetInt32()));
            await env.SaveAsync(table, [Update(["1"], Cell("V", "1", "0"))]);
            Assert.Contains("its type are not edited here", await (await env.ApplyAsync(table, [Update(["1"], Cell("G", "x", "y"))]).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
        }

        // The server takes more than the driver can read.
        [Fact]
        public async Task A_row_that_the_driver_cannot_read_is_named_and_can_be_left_out()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, z TIMESTAMP WITH TIME ZONE)", "INSERT INTO @T VALUES (1, TIMESTAMP '2026-01-01 00:00:00 -13:30')",
                "INSERT INTO @T VALUES (2, TIMESTAMP '9999-12-31 23:59:59 -10:00')", "INSERT INTO @T VALUES (3, TIMESTAMP '2026-01-01 00:00:00 -10:00')");

            foreach (var filter in new[] { "id = 1", "id = 2" })
            {
                Assert.StartsWith("Oracle's driver can't read a value of the column \"Z\"", await (await env.RowsAsync(table, filter).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
            }
            Assert.Equal("2026-01-01 00:00:00.000000 -10:00", ValuesOf(await env.LoadAsync(table, "id > 2")).Single()[1]);
        }

        // The calendar's first day in a region: Free keeps it, and the driver can't make a value of it; XE stores the next day without an error, and that can be read.
        [Fact]
        public async Task The_calendar_s_first_day_does_not_break_the_load()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, z TIMESTAMP WITH TIME ZONE)",
                "INSERT INTO @T VALUES (1, TO_TIMESTAMP_TZ('-4712-01-01 00:00:00 Europe/Berlin', 'SYYYY-MM-DD HH24:MI:SS TZR'))");

            var response = await env.RowsAsync(table);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.StartsWith("Oracle's driver can't read a value of the column \"Z\"", await response.ErrorMessageAsync());
            }
        }

        // Right after the table was made, when Oracle can't read it yet in a read-only transaction.
        [Theory]
        [InlineData("v = 'a;b'", 1)]
        [InlineData("v LIKE '%b%' -- a comment at the end", 2)]
        [InlineData("/* first */ (id = 1 OR id = 3)", 2)]
        [InlineData("v = 'it''s' or v = q'[it's]'", 1)]
        [InlineData("v = ':b' or id = 2", 1)]
        public async Task A_filter_narrows_the_rows(string filter, int rows)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v VARCHAR2(10))",
                "INSERT INTO @T VALUES (1, 'a;b')", "INSERT INTO @T VALUES (2, 'b')", "INSERT INTO @T VALUES (3, 'it''s')");

            Assert.Equal(rows, (await env.LoadAsync(table, filter)).GetProperty("rows").GetArrayLength());
        }

        [Theory]
        [InlineData("id = 1; DELETE FROM d", "The filter must be one condition, without a semicolon.")]
        [InlineData("id = 1) OR (1 = 1", "The filter's brackets don't match, or a quote or a comment in it isn't closed.")]
        [InlineData("id = 1) UNION SELECT 1, 'x' FROM dual -- ", "The filter's brackets don't match, or a quote or a comment in it isn't closed.")]
        [InlineData("id = :x", "In the filter, a name after a colon stands for a value, and this app doesn't ask for one. Write the value itself.")]
        [InlineData("-- nothing", "The filter is only a comment. Write a condition, or leave the filter empty.")]
        [InlineData("nope = 1", "ORA-00904: \"NOPE\": invalid identifier")]
        [InlineData("id = 1 FOR UPDATE", "ORA-00907: missing right parenthesis")]
        [InlineData("writes() = 1", "ORA-14551: ")]
        public async Task A_filter_cannot_be_anything_else(string filter, string message)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v VARCHAR2(10))", "INSERT INTO @T VALUES (1, 'a')",
                "CREATE FUNCTION writes RETURN NUMBER IS BEGIN INSERT INTO @T VALUES (2, 'b'); RETURN 1; END;");

            Assert.StartsWith(message, await (await env.RowsAsync(table, filter).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
            Assert.Single(ValuesOf(await env.LoadAsync(table)));
        }

        // Its connection doesn't go back into the pool: schema and formats are set again at every open, but a package's variables and a role are not.
        [Fact]
        public async Task A_filter_that_changes_the_session_leaves_nothing_behind()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v DATE)", "INSERT INTO @T VALUES (1, DATE '2026-01-05')",
                """
                CREATE PACKAGE counted AS calls NUMBER := 0; FUNCTION turn RETURN NUMBER; END;
                """,
                """
                CREATE PACKAGE BODY counted AS FUNCTION turn RETURN NUMBER IS BEGIN calls := calls + 1; RETURN calls; END; END;
                """,
                """
                CREATE FUNCTION turns RETURN NUMBER IS BEGIN
                  EXECUTE IMMEDIATE 'ALTER SESSION SET CURRENT_SCHEMA = SYSTEM'; EXECUTE IMMEDIATE 'ALTER SESSION SET TIME_ZONE = ''+05:00'''; RETURN 1;
                END;
                """);

            Assert.Single(ValuesOf(await env.LoadAsync(table, "turns() = 1")));

            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(["1", "2026-01-05 00:00:00"], ValuesOf(await env.LoadAsync(table)).Single().ToList());
            }
            await env.SaveAsync(table, [Update(["1"], Cell("V", "2026-01-06", "2026-01-05 00:00:00"))]);
            // A package's variables live as long as the session, and only a new one has them as they were.
            for (var i = 0; i < 3; i++)
            {
                Assert.Single(ValuesOf(await env.LoadAsync(table, "counted.turn() = 1")));
            }
        }

        // The next change must not go to the other schema's table.
        [Fact]
        public async Task A_trigger_that_changes_the_session_s_schema_does_not_lead_to_another_table()
        {
            await using var other = await NewEnvAsync();
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (1, 0)", "INSERT INTO @T VALUES (2, 0)",
                $"CREATE TRIGGER @T_U AFTER UPDATE ON @T BEGIN EXECUTE IMMEDIATE 'ALTER SESSION SET CURRENT_SCHEMA = {other.User}'; END;");
            await other.ExecAsync($"CREATE TABLE {table} (id NUMBER PRIMARY KEY, v NUMBER)", $"INSERT INTO {table} VALUES (2, 0)", $"GRANT SELECT, UPDATE ON {table} TO {env.User}");

            await env.SaveAsync(table, [Update(["1"], Cell("V", "1", "0")), Update(["2"], Cell("V", "1", "0"))]);

            Assert.Equal(["1", "1"], await LinesAsync(env.User, $"SELECT v FROM {table}"));
            Assert.Equal(["0"], await LinesAsync(other.User, $"SELECT v FROM {table}"));
        }

        [Fact]
        public async Task A_load_that_takes_too_long_is_stopped()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY)", "INSERT INTO @T SELECT level FROM dual CONNECT BY level <= 100");
            await using var client = await _fixture.OpenAsync(env.User, UserPassword);
            ((OracleTableEditor)client.TableData).LimitSeconds = 3;
            var clock = Stopwatch.StartNew();

            var refused = await Assert.ThrowsAnyAsync<Exception>(() => client.TableData.GetRows(env.User, table,
                "(SELECT COUNT(*) FROM all_objects a, all_objects b, all_objects c WHERE a.object_id + b.object_id + c.object_id = id) = 0", 1000, 10_000));

            Assert.StartsWith("Loading the rows took longer than 45 seconds", refused.Message);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(12), $"Took {clock.Elapsed}.");
        }

        // ---- Values ----

        // Every kind of column: inserted, shown, changed with the shown values as the old ones, set to NULL, deleted. Each step's review script, run by the app on a twin table,
        // must leave the same bytes.
        [Fact]
        public async Task A_value_is_saved_as_typed_and_the_script_does_the_same()
        {
            await using var env = await NewEnvAsync();
            const string Create = """
                CREATE TABLE @T (id NUMBER PRIMARY KEY, c VARCHAR2(200), nc NVARCHAR2(50), ch CHAR(5), nch NCHAR(5), i NUMBER(10), big NUMBER, de NUMBER(10,2), tens NUMBER(5,-2), fl FLOAT(20),
                    f BINARY_FLOAT, d BINARY_DOUBLE, dt DATE, ts TIMESTAMP(3), tz TIMESTAMP(6) WITH TIME ZONE, tr TIMESTAMP WITH TIME ZONE, tl TIMESTAMP(6) WITH LOCAL TIME ZONE,
                    ds INTERVAL DAY(3) TO SECOND(2), ym INTERVAL YEAR(4) TO MONTH, cl CLOB, ncl NCLOB, j JSON)
                """;
            var (applied, scripted) = (await env.NewTableAsync(Create), await env.NewTableAsync(Create));
            const string Odd = "a\0b\\c'd\"e\r\nf\u2028g😀&h :x\u001a/* -- ;\n/\n";
            (string Column, string Typed, string Shown)[] first =
            [
                ("C", Odd, Odd), ("NC", Odd, Odd), ("CH", "ab", "ab   "), ("NCH", "Ā😀", "Ā😀  "), ("I", "-012", "-12"), ("BIG", "1e-5", "0.00001"), ("DE", "-1.50", "-1.5"),
                ("TENS", "12300", "12300"), ("FL", "1234.56", "1234.56"), ("F", "0.12345679", "0.12345679"), ("D", "0.30000000000000004", "0.30000000000000004"),
                ("DT", "2026-01-05", "2026-01-05 00:00:00"), ("TS", "2026-01-05 10:00:00.780", "2026-01-05 10:00:00.780"), ("TZ", "2026-01-05 10:00:00.000001 +02:00", "2026-01-05 10:00:00.000001 +02:00"),
                ("TR", "2026-06-01 12:00:00 Europe/Berlin", "2026-06-01 12:00:00.000000 Europe/Berlin"), ("TL", "2026-06-01 12:00:00.5", "2026-06-01 12:00:00.500000"),
                ("DS", "-5 4:03:02.10", "-005 04:03:02.10"), ("YM", "1-6", "+0001-06"), ("CL", Odd, Odd), ("NCL", Odd, Odd), ("J", "{\"a\": [1, 2.5, \"é😀\"]}", "{\"a\":[1,2.5,\"é😀\"]}"),
            ];
            (string Column, string Typed)[] second =
            [
                ("C", "Ā 'x "), ("NC", "x"), ("CH", "a b  "), ("NCH", "abcde"), ("I", "0"), ("BIG", "9999999999999999999999999999999999999999"), ("DE", "99999999.99"), ("TENS", "-9999900"),
                ("FL", "0.000001"), ("F", "1E-45"), ("D", "-Infinity"), ("DT", "-0044-03-15 12:00:00"), ("TS", "9999-12-31 23:59:59.999"), ("TZ", "2026-01-01 00:00:00 -05:00"),
                ("TR", "2026-10-25 02:30:00 +01:00"), ("TL", "1970-01-01 00:00:01"), ("DS", "-999 23:59:59.05"), ("YM", "-9999-11"), ("CL", new string('é', 9000)), ("NCL", string.Concat(Enumerable.Repeat("😀", 3000))),
                ("J", "[]"),
            ];

            async Task BothAsync(object change)
            {
                await env.SaveAsync(applied, [change]);
                Assert.Null(await env.RunAsync(await env.ScriptAsync(scripted, [change])));
                Assert.Equal(await DumpAsync(env.User, applied), await DumpAsync(env.User, scripted));
            }

            await BothAsync(Insert([Cell("ID", "1"), .. first.Select(v => Cell(v.Column, v.Typed))]));
            var shown = ValuesOf(await env.LoadAsync(applied)).Single()[1..];
            Assert.Equal(first.Select(v => v.Shown), shown);
            await BothAsync(Update(["1"], second.Select((v, i) => Cell(v.Column, v.Typed, shown[i])).ToArray()));
            shown = ValuesOf(await env.LoadAsync(applied)).Single()[1..];
            Assert.Equal(new string('é', 9000), shown[18]);
            Assert.Equal(["2026-01-01 00:00:00.000000 -05:00", "2026-10-25 02:30:00.000000 +01:00", "1970-01-01 00:00:01.000000", "-999 23:59:59.05"], shown[13..17].Select(value => value!));
            await BothAsync(Update(["1"], second.Select((v, i) => Cell(v.Column, null, shown[i])).ToArray()));
            await BothAsync(Update(["1"], Cell("C", "z"), Cell("CL", "y"), Cell("J", "1")));
            await BothAsync(Delete("1"));

            Assert.Equal("", await DumpAsync(env.User, applied));
        }

        // What Oracle changes without an error is refused before anything runs (OracleEditValueTests has every case).
        [Theory]
        [InlineData("NUMBER(10,2)", "1.234", "NUMBER(10,2) keeps 2 decimal places, and the value has more")]
        [InlineData("BINARY_FLOAT", "0.123456789", "BINARY_FLOAT keeps about 7 significant digits, and the value has more")]
        [InlineData("DATE", "2026-01-05 10:00:00.6", "DATE keeps whole seconds, and the value has a fraction of a second")]
        [InlineData("DATE", "1582-10-10", "the calendar has no such day: 4 October 1582 was followed by the 15th")]
        [InlineData("JSON", "{a: 1}", "it isn't JSON as the standard has it: names and texts are in double quotes, and no comma comes after the last one")]
        public async Task A_value_the_server_would_change_is_refused(string type, string typed, string problem)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync($"CREATE TABLE @T (id NUMBER PRIMARY KEY, v {type})");

            Assert.Equal($"Change 1: the value for \"V\" can't be saved as it was typed: {problem}.", await env.RefuseAsync(table, Insert(Cell("ID", "1"), Cell("V", typed))));
        }

        // By the server's own table of the regions. Some machines have no summer time for CET. Lord Howe goes back by half an hour.
        [Theory]
        [InlineData("2026-10-25 02:30:00 Europe/Berlin", "comes twice in its region")]
        [InlineData("2026-10-25 02:30:00 CET", "comes twice in its region")]
        [InlineData("2026-04-05 01:45:00 Australia/Lord_Howe", "comes twice in its region")]
        [InlineData("1850-06-01 12:00:00 America/Juneau", "an offset must be between")]
        [InlineData("9999-12-31 23:00:00 America/New_York", "outside the years 1 to 9999")]
        [InlineData("0001-01-01 00:00:00 Europe/Berlin", "outside the years 1 to 9999")]
        [InlineData("-4712-01-01 00:00:00 Europe/Berlin", "the calendar's first day")]
        [InlineData("2026-10-25 03:00:00 Europe/Berlin", null)]
        [InlineData("2026-10-25 01:59:59 Europe/Berlin", null)]
        public async Task A_time_in_a_region_is_looked_up_on_the_server(string typed, string? problem)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, z TIMESTAMP WITH TIME ZONE)");
            var change = Insert(Cell("ID", "1"), Cell("Z", typed));

            if (problem is null)
            {
                await env.SaveAsync(table, [change]);
                Assert.StartsWith(typed[..19], ValuesOf(await env.LoadAsync(table)).Single()[1]);
                return;
            }
            Assert.Contains(problem, await env.RefuseAsync(table, change));
        }

        // What only the server can tell is its error, and everything is undone.
        [Theory]
        [InlineData("V", "ééé", "ORA-12899: ")]
        [InlineData("N", "1000", "ORA-01438: ")]
        [InlineData("D", "2026-02-30", "ORA-01839: ")]
        [InlineData("Z", "2026-03-29 02:30:00 Europe/Berlin", "ORA-01878: ")]
        [InlineData("J", "{\"a\": 1, \"a\": 2}", "ORA-40")]
        [InlineData("ID", "1", "ORA-00001: ")]
        public async Task What_the_server_refuses_undoes_everything(string column, string value, string message)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v VARCHAR2(5), n NUMBER(3), d DATE, z TIMESTAMP WITH TIME ZONE, j JSON)",
                "INSERT INTO @T (id, v) VALUES (1, 'a')");

            var changes = new[] { Update(["1"], Cell("V", "b", "a")), column == "ID" ? Insert(Cell("ID", value)) : Insert(Cell("ID", "2"), Cell(column, value)) };

            Assert.StartsWith(message, await env.FailAsync(table, 1, changes));
        }

        // Also where the client sends an empty text; an empty CLOB is not NULL, and is still found.
        [Fact]
        public async Task An_empty_text_is_NULL_and_an_empty_clob_is_not()
        {
            await using var env = await NewEnvAsync();
            string[] create = ["CREATE TABLE @T (id NUMBER PRIMARY KEY, v VARCHAR2(5), c CLOB, n VARCHAR2(5) NOT NULL)", "INSERT INTO @T VALUES (1, 'a', EMPTY_CLOB(), 'n')"];
            var (applied, scripted) = (await env.NewTableAsync(create), await env.NewTableAsync(create));
            Assert.Equal(["1", "a", "", "n"], ValuesOf(await env.LoadAsync(applied)).Single().ToList());
            object[] changes = [Update(["1"], Cell("V", "", "a"), Cell("C", "b", ""))];

            await env.SaveAsync(applied, changes);
            Assert.Null(await env.RunAsync(await env.ScriptAsync(scripted, changes)));

            Assert.Equal(["1", null, "b", "n"], ValuesOf(await env.LoadAsync(applied)).Single().ToList());
            Assert.Equal(await DumpAsync(env.User, applied), await DumpAsync(env.User, scripted));
            Assert.Equal("Change 1: the column \"N\" doesn't allow NULL, and to Oracle an empty text is NULL.", await env.RefuseAsync(applied, Update(["1"], Cell("N", "", "n"))));
        }

        [Fact]
        public async Task A_boolean_is_saved_where_the_server_has_them()
        {
            await using var env = await NewEnvAsync();
            string[] create = ["CREATE TABLE @T (id NUMBER PRIMARY KEY, v BOOLEAN)", "INSERT INTO @T VALUES (1, TRUE)"];
            (string Applied, string Scripted) tables;
            try
            {
                tables = (await env.NewTableAsync(create), await env.NewTableAsync(create));
            }
            catch (OracleException ex) when (ex.Number == 902)
            {
                return;
            }

            foreach (object change in new[] { Update(["1"], Cell("V", "false", "true")), Insert(Cell("ID", "2"), Cell("V", "TRUE")) })
            {
                await env.SaveAsync(tables.Applied, [change]);
                Assert.Null(await env.RunAsync(await env.ScriptAsync(tables.Scripted, [change])));
            }

            Assert.Equal(["false", "true"], ValuesOf(await env.LoadAsync(tables.Applied)).Select(row => row[1]));
            Assert.Equal(await DumpAsync(env.User, tables.Applied), await DumpAsync(env.User, tables.Scripted));
        }

        // Oracle's JSON has types that its text doesn't show.
        [Fact]
        public async Task Json_with_a_date_or_a_double_in_it_is_not_overwritten()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, j JSON, v NUMBER)", "INSERT INTO @T VALUES (1, JSON_OBJECT('a' VALUE SYSTIMESTAMP RETURNING JSON), 0)",
                "INSERT INTO @T VALUES (2, JSON_OBJECT('a' VALUE 1.5d RETURNING JSON), 0)", "INSERT INTO @T VALUES (3, JSON('{\"a\": 1}'), 0)");
            var rows = ValuesOf(await env.LoadAsync(table));

            foreach (var row in rows[..2])
            {
                Assert.StartsWith("The JSON in \"J\" has dates, binary data or floating-point numbers", await env.FailAsync(table, 1, [Update(["3"], Cell("V", "1", "0")), Update([row[0]!], Cell("J", "{}", row[1]))]));
                // The review script of the same change finds no row, so it doesn't overwrite it either.
                var before = await DumpAsync(env.User, table);
                Assert.Null(await env.RunAsync(await env.ScriptAsync(table, [Update([row[0]!], Cell("J", "{}", row[1]))])));
                Assert.Equal(before, await DumpAsync(env.User, table));
            }
            // Another column of the row, and the value as a whole, can change.
            await env.SaveAsync(table, [Update(["1"], Cell("V", "1", "0")), Update(["2"], Cell("J", null, rows[1][1])), Update(["3"], Cell("J", "{}", rows[2][1]))]);
            // Plain JSON the script does overwrite.
            Assert.Null(await env.RunAsync(await env.ScriptAsync(table, [Update(["3"], Cell("J", "{\"b\":2}", "{}"))])));
            Assert.Equal("{\"b\":2}", ValuesOf(await env.LoadAsync(table))[2][1]);
        }

        // ---- Finding the row ----

        // By its exact key, never by one that reads or rounds the same. The keys as SQL, and the one to change as it is shown.
        [Theory]
        [InlineData("VARCHAR2(10)", "'a'|'A'|'a '", "a")]
        [InlineData("VARCHAR2(10) COLLATE BINARY_CI", "'a'|'b'", "a")]
        [InlineData("NVARCHAR2(10)", "N'x'|N'X'", "X")]
        [InlineData("CHAR(3)", "'x'|'y'", "x  ")]
        [InlineData("NUMBER", "1|1.0000000000000000000000000000000000001", "1")]
        [InlineData("FLOAT", "0.1|0.11", "0.1")]
        [InlineData("BINARY_FLOAT", "0.1f|0.12345679f", "0.12345679")]
        [InlineData("BINARY_DOUBLE", "0.3d|0.30000000000000004d", "0.30000000000000004")]
        [InlineData("DATE", "DATE '2026-01-01'|DATE '2026-01-01' + 1/86400", "2026-01-01 00:00:01")]
        [InlineData("TIMESTAMP(9)", "TIMESTAMP '2026-01-01 00:00:00'|TIMESTAMP '2026-01-01 00:00:00.000000001'", "2026-01-01 00:00:00.000000001")]
        [InlineData("TIMESTAMP(6) WITH LOCAL TIME ZONE", "TIMESTAMP '2026-10-25 00:30:00 +00:00'|TIMESTAMP '2026-10-25 01:30:00 +00:00'", "2026-10-25 01:30:00.000000")]
        [InlineData("INTERVAL DAY TO SECOND", "INTERVAL '-1' SECOND|INTERVAL '1' SECOND", "-00 00:00:01.000000")]
        [InlineData("INTERVAL YEAR TO MONTH", "INTERVAL '-1' MONTH|INTERVAL '1' MONTH", "-00-01")]
        [InlineData("RAW(4)", "'00'|'0000'", "00")]
        [InlineData("BOOLEAN", "TRUE|FALSE", "true")]
        public async Task The_row_with_exactly_this_key_is_changed(string type, string keys, string key)
        {
            await using var env = await NewEnvAsync();
            string[] create = [$"CREATE TABLE @T (k {type} PRIMARY KEY, v NUMBER)", .. keys.Split('|').Select(k => $"INSERT INTO @T VALUES ({k}, 0)")];
            string table;
            try
            {
                table = await env.NewTableAsync(create);
            }
            // A collation needs MAX_STRING_SIZE = EXTENDED, which neither server of the tests has; a BOOLEAN needs Oracle 23.
            catch (OracleException ex) when ((type.Contains("COLLATE") && ex.Number == 43929) || (type == "BOOLEAN" && ex.Number == 902))
            {
                return;
            }
            var shown = ValuesOf(await env.LoadAsync(table)).Select(row => row[0]).ToList();
            Assert.Contains(key, shown);

            await env.SaveAsync(table, [Update([key], Cell("V", "1", "0"))]);
            Assert.Equal(shown.Select(k => k == key ? "1" : "0"), ValuesOf(await env.LoadAsync(table)).Select(row => row[1]));
            Assert.Null(await env.RunAsync(await env.ScriptAsync(table, [Delete(key)])));
            Assert.Equal(shown.Where(k => k != key), ValuesOf(await env.LoadAsync(table)).Select(row => row[0]));
        }

        [Theory]
        [InlineData("VARCHAR2(10)", "'a'", "'a '")]
        [InlineData("CLOB", "'a'", "'A'")]
        [InlineData("CLOB", "'a'", "EMPTY_CLOB()")]
        [InlineData("CLOB", "EMPTY_CLOB()", "NULL")]
        [InlineData("BINARY_DOUBLE", "0.1d", "0.10000000000000002d")]
        [InlineData("TIMESTAMP WITH TIME ZONE", "TIMESTAMP '2026-01-01 12:00:00 +02:00'", "TIMESTAMP '2026-01-01 10:00:00 +00:00'")]
        [InlineData("TIMESTAMP WITH TIME ZONE", "TIMESTAMP '2026-10-25 02:30:00 Europe/Berlin CET'", "TIMESTAMP '2026-10-25 02:30:00 +01:00'")]
        [InlineData("JSON", "JSON('{\"a\":1}')", "JSON('{\"a\":\"1\"}')")]
        [InlineData("NUMBER", "1", "NULL")]
        [InlineData("NUMBER", "NULL", "0")]
        public async Task Somebody_elses_change_is_never_overwritten(string type, string loaded, string theirs)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync($"CREATE TABLE @T (id NUMBER PRIMARY KEY, v {type}, w NUMBER)", $"INSERT INTO @T VALUES (1, {loaded}, 0)");
            var shown = ValuesOf(await env.LoadAsync(table)).Single()[1];
            await env.ExecAsync($"UPDATE {table} SET v = {theirs}");

            Assert.Equal(RowChanged, await env.FailAsync(table, 0, [Update(["1"], Cell("V", null, shown))]));
            await env.SaveAsync(table, [Update(["1"], Cell("W", "1", "0"))]);
        }

        // ---- Locks ----

        private static async Task<OracleTransaction> HoldAsync(OracleConnection other, string statement)
        {
            var held = other.BeginTransaction();
            await ExecAsync(other, statement);
            return held;
        }

        [Theory]
        [InlineData("UPDATE @T SET v = 9 WHERE id = 2")]
        [InlineData("LOCK TABLE @T IN EXCLUSIVE MODE")]
        public async Task A_lock_that_stays_is_waited_for_5_seconds_and_nothing_is_saved_later(string theirs)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (1, 0)", "INSERT INTO @T VALUES (2, 0)");
            await using var other = await OpenAsync(env.User);
            var held = await HoldAsync(other, theirs.Replace("@T", table));
            var clock = Stopwatch.StartNew();

            var error = await env.FailAsync(table, theirs.StartsWith("LOCK", StringComparison.Ordinal) ? 0 : 1, [Update(["1"], Cell("V", "1", "0")), Update(["2"], Cell("V", "1", "0"))]);

            Assert.Equal(Locked, error);
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(4.5), TimeSpan.FromSeconds(9));
            await held.RollbackAsync();
            await NothingWaitsAsync(env.User);
            Assert.Equal(["0", "0"], await LinesAsync(env.User, $"SELECT v FROM {table}"));
        }

        [Fact]
        public async Task A_change_that_is_being_made_is_waited_for_and_not_overwritten()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (1, 0)");
            await using var other = await OpenAsync(env.User);
            var held = await HoldAsync(other, $"UPDATE {table} SET v = 9");

            var apply = env.ApplyAsync(table, [Update(["1"], Cell("V", "1", "0"))]);
            await SomethingWaitsAsync(env.User);
            await held.CommitAsync();

            var body = await (await apply.ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.False(body.GetProperty("applied").GetBoolean());
            Assert.Equal(RowChanged, body.GetProperty("error").GetString());
            Assert.Equal(["9"], await LinesAsync(env.User, $"SELECT v FROM {table}"));
        }

        private async Task SomethingWaitsAsync(string user)
        {
            var clock = Stopwatch.StartNew();
            while (await _fixture.ScalarAsync($"SELECT COUNT(*) FROM v$session WHERE username = '{user}' AND event LIKE 'enq:%'") == 0)
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "Nothing ever waited for a lock.");
                await Task.Delay(100);
            }
        }

        private async Task NothingWaitsAsync(string user) => Assert.True(await _fixture.NothingRunsAsync(user, TimeSpan.FromSeconds(10)));

        // Nothing ends an insert that waits for another session's row with the same key (tried: not the driver's Cancel). So the connection is given up, and
        // when the other session lets go the insert goes through: it must never be committed. The same after the browser went away.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task An_insert_that_waits_for_the_same_key_is_given_up_and_never_saved(bool stop)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY)", "INSERT INTO @T VALUES (1)");
            await using var other = await OpenAsync(env.User);
            var held = await HoldAsync(other, $"INSERT INTO {table} VALUES (2)");
            await using var client = await _fixture.OpenAsync(env.User, UserPassword);
            var editor = (OracleTableEditor)client.TableData;
            editor.LimitSeconds = stop ? 45 : 3;
            using var gone = new CancellationTokenSource();
            var clock = Stopwatch.StartNew();

            var apply = editor.Apply(env.User, table, [InsertOf("3"), InsertOf("2"), new TableChange { Kind = TableChangeKind.Delete, Key = ["1"] , Cells = [] }], gone.Token);
            if (stop)
            {
                await SomethingWaitsAsync(env.User);
                clock.Restart();
                await gone.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => apply);
            }
            else
            {
                var failure = await Assert.ThrowsAsync<TableChangeFailedException>(() => apply);
                Assert.StartsWith("The changes took longer than 45 seconds and were stopped.", failure.Message);
                Assert.Equal(1, failure.ChangeIndex);
                Assert.False(failure.MayBeSaved);
            }

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(11), $"Took {clock.Elapsed}.");
            Assert.NotNull(editor.StillBusy);
            Assert.False(editor.StillBusy.IsCompleted);
            await held.RollbackAsync();
            await editor.StillBusy.WaitAsync(TimeSpan.FromSeconds(10));
            await NothingWaitsAsync(env.User);
            Assert.Equal(["1"], await LinesAsync(env.User, $"SELECT id FROM {table}"));
        }

        [Fact]
        public async Task Deletes_run_first_then_updates_then_inserts()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (1, 1)", "INSERT INTO @T VALUES (2, 2)");

            await env.SaveAsync(table, [Insert(Cell("ID", "2"), Cell("V", "9")), Update(["2"], Cell("ID", "1", "2")), Delete("1")]);

            Assert.Equal(["1 2", "2 9"], await LinesAsync(env.User, $"SELECT id || ' ' || v FROM {table} ORDER BY id"));
        }

        // ---- The commit ----

        [Fact]
        public async Task A_constraint_that_is_checked_at_the_commit_undoes_everything()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER CHECK (v > 0) INITIALLY DEFERRED)", "INSERT INTO @T VALUES (1, 1)");
            object[] changes = [Update(["1"], Cell("V", "-1", "1"))];

            var error = await env.FailAsync(table, null, changes);

            Assert.Contains("ORA-02290", error);
            Assert.Contains("ORA-02290", await env.RunAsync(await env.ScriptAsync(table, changes)));
            Assert.Equal(["1"], await LinesAsync(env.User, $"SELECT v FROM {table}"));
        }

        // The server refreshes the view within the commit.
        [Fact]
        public async Task A_materialized_view_that_refuses_the_change_at_the_commit_undoes_everything()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (1, 1)", "CREATE MATERIALIZED VIEW LOG ON @T",
                "CREATE MATERIALIZED VIEW @T_M REFRESH FAST ON COMMIT AS SELECT * FROM @T", "ALTER TABLE @T_M ADD CHECK (v > 0)");

            Assert.Contains("ORA-02290", await env.FailAsync(table, null, [Update(["1"], Cell("V", "-1", "1"))]));
        }

        [Fact]
        public async Task A_session_that_ends_during_a_change_saves_nothing()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (1, 0)");
            await using var other = await OpenAsync(env.User);
            var held = await HoldAsync(other, $"INSERT INTO {table} VALUES (2, 0)");
            var apply = env.ApplyAsync(table, [Update(["1"], Cell("V", "1", "0")), Insert(Cell("ID", "2"))]);
            await SomethingWaitsAsync(env.User);

            await ExecAsync(OracleServerFixture.SystemUser, $"""
                BEGIN
                  FOR s IN (SELECT sid, serial# AS serial_number FROM v$session WHERE username = '{env.User}' AND event LIKE 'enq:%') LOOP
                    BEGIN
                      EXECUTE IMMEDIATE 'ALTER SYSTEM KILL SESSION ''' || s.sid || ',' || s.serial_number || ''' IMMEDIATE';
                    EXCEPTION WHEN OTHERS THEN
                      -- "Marked for kill" is no failure.
                      IF SQLCODE != -31 THEN RAISE; END IF;
                    END;
                  END LOOP;
                END;
                """);

            var body = await (await apply.ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.False(body.GetProperty("applied").GetBoolean());
            Assert.Equal(1, body.GetProperty("failedChange").GetInt32());
            Assert.False(body.GetProperty("mayBeSaved").GetBoolean());
            await held.RollbackAsync();
            Assert.Equal(["0"], await LinesAsync(env.User, $"SELECT v FROM {table}"));
            // The next request has a working connection.
            await env.SaveAsync(table, [Update(["1"], Cell("V", "2", "0"))]);
        }

        // Below the editor, so that the proxy can be told when the COMMIT comes. What the user reads is in OracleTableEditorTests.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_commit_without_an_answer_is_not_confirmed(bool stalls)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY)");
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            var connections = new OracleConnections(new Providers.Abstractions.ConnectionSettings
            {
                ServerType = Providers.Abstractions.ServerType.Oracle, ServerName = "127.0.0.1", Port = proxy.Port, UserName = env.User, Password = UserPassword, DatabaseName = _fixture.Service
            }, [IPAddress.Loopback]);
            var opened = await connections.OpenAsync(null, pooled: true, CancellationToken.None);
            var transaction = new OracleGuardedTransaction(opened.Connection, connections, opened.Session);
            await transaction.ChangeAsync($"INSERT INTO {table} VALUES (1)", [], 30, CancellationToken.None);

            if (stalls)
            {
                proxy.Stall();
            }
            else
            {
                proxy.Arm(1, deliver: true);
            }
            await Assert.ThrowsAsync<OracleGuardedTransaction.NotConfirmedException>(() => transaction.CommitAsync().WaitAsync(TimeSpan.FromSeconds(15)));

            Assert.Equal(stalls, transaction.StillBusy is not null);
            await transaction.EndAsync().WaitAsync(TimeSpan.FromSeconds(10));
            if (!stalls)
            {
                // The server had it all the same.
                Assert.Equal(["1"], await LinesAsync(env.User, $"SELECT id FROM {table}"));
                await opened.Connection.DisposeAsync();
            }
        }

        // ---- The script ----

        // Oracle can't join hundreds of pieces to a CLOB, so a text with that many lines needs more than one. Also as the value that was loaded.
        [Fact]
        public async Task The_script_takes_texts_of_many_lines()
        {
            await using var env = await NewEnvAsync();
            string[] create = ["CREATE TABLE @T (id NUMBER PRIMARY KEY, c CLOB, n NCLOB, j JSON, v VARCHAR2(4000))"];
            var (applied, scripted) = (await env.NewTableAsync(create), await env.NewTableAsync(create));
            string Lines(string line, string end, int count) => string.Concat(Enumerable.Repeat(line + end, count));
            var json = "[" + string.Join(",\n", Enumerable.Range(1000, 900).Select(i => $"{{\"a\": {i}}}")) + "]";
            object[] inserts = [Insert(Cell("ID", "1"), Cell("C", Lines("é 'x'", "\r\n", 1200)), Cell("N", Lines("漢", "\r\n", 3000)), Cell("J", json), Cell("V", Lines("a", "\n", 2000)))];

            await env.SaveAsync(applied, inserts);
            Assert.Null(await env.RunAsync(await env.ScriptAsync(scripted, inserts)));
            var loaded = ValuesOf(await env.LoadAsync(applied)).Single();
            Assert.Equal(loaded, ValuesOf(await env.LoadAsync(scripted)).Single());
            Assert.Equal(Lines("é 'x'", "\r\n", 1200), loaded[1]);

            object[] updates = [Update(["1"], Cell("C", "c", loaded[1]), Cell("N", "n", loaded[2]), Cell("J", "[]", loaded[3]), Cell("V", "v", loaded[4]))];
            await env.SaveAsync(applied, updates);
            Assert.Null(await env.RunAsync(await env.ScriptAsync(scripted, updates)));
            Assert.Equal(["1", "c", "n", "[]", "v"], ValuesOf(await env.LoadAsync(scripted)).Single().ToList());
        }

        [Fact]
        public async Task The_script_does_not_check_row_counts_and_says_so()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (1, 0)", "INSERT INTO @T VALUES (2, 0)");
            var script = await env.ScriptAsync(table, [Update(["1"], Cell("V", "5", "0")), Update(["2"], Cell("V", "5", "0"))]);
            await env.ExecAsync($"UPDATE {table} SET v = 9 WHERE id = 2");

            Assert.Null(await env.RunAsync(script));

            Assert.Contains("-- This script doesn't check that: it commits all the same.\n", script);
            Assert.Equal(["5", "9"], await LinesAsync(env.User, $"SELECT v FROM {table} ORDER BY id"));
        }

        // The app's Run takes the whole script for one transaction.
        [Fact]
        public async Task An_error_in_the_script_undoes_it_all()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (1, 0)");

            var error = await env.RunAsync(await env.ScriptAsync(table, [Update(["1"], Cell("V", "5", "0")), Insert(Cell("ID", "1"))]));

            Assert.Contains("ORA-00001: ", error);
            Assert.Equal(["0"], await LinesAsync(env.User, $"SELECT v FROM {table}"));
        }

        // ---- What can't be changed here ----

        [Theory]
        [InlineData("CREATE TABLE @T (id NUMBER)", null)]
        [InlineData("CREATE GLOBAL TEMPORARY TABLE @T (id NUMBER PRIMARY KEY) ON COMMIT PRESERVE ROWS", "This is a temporary table: ")]
        [InlineData("CREATE MATERIALIZED VIEW @T AS SELECT id FROM anchor", "This is a materialized view: ")]
        [InlineData("CREATE TABLE @T (id NUMBER PRIMARY KEY)|ALTER TABLE @T READ ONLY", "This table is switched to read-only ")]
        [InlineData("CREATE TABLE @T (id NUMBER PRIMARY KEY)|ALTER TABLE @T DISABLE PRIMARY KEY", "The table's primary key is disabled")]
        public async Task A_table_that_cannot_be_changed_here_says_why(string statements, string? reason)
        {
            await using var env = await NewEnvAsync();
            await env.ExecAsync("CREATE TABLE anchor (id NUMBER PRIMARY KEY)", "INSERT INTO anchor VALUES (1)");
            var table = await env.NewTableAsync(statements.Split('|'));

            var body = await env.LoadAsync(table);

            Assert.False(body.GetProperty("hasPrimaryKey").GetBoolean());
            var shown = body.GetProperty("readOnlyReason").GetString();
            Assert.StartsWith(reason ?? "", shown ?? "");
            Assert.Equal(shown ?? "The table has no primary key, so its rows can't be changed here.", await env.RefuseAsync(table, Insert(Cell("ID", "2"))));
        }

        // Data redaction: the user sees made-up keys, and a change would go to the row that really has the key. One row alone shows nothing odd.
        [Theory]
        [InlineData("DBMS_REDACT.RANDOM")]
        [InlineData("DBMS_REDACT.FULL")]
        public async Task Rows_whose_real_keys_are_hidden_are_not_changed(string how)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T SELECT level + 1000, 0 FROM dual CONNECT BY level <= 500");
            Assert.True((await env.LoadAsync(table)).GetProperty("hasPrimaryKey").GetBoolean());
            await _fixture.RunAsSysAsync($"""
                begin
                  dbms_redact.add_policy(object_schema => '{env.User}', object_name => '{table}', policy_name => '{table}', column_name => 'ID', function_type => {how}, expression => '1=1');
                end;
                /
                """);

            foreach (var filter in new[] { null, "id = 1005", "id BETWEEN 1300 AND 1320" })
            {
                var body = await env.LoadAsync(table, filter);

                Assert.NotEqual(0, body.GetProperty("rows").GetArrayLength());
                Assert.False(body.GetProperty("hasPrimaryKey").GetBoolean());
                Assert.Contains("(data redaction,", body.GetProperty("readOnlyReason").GetString());
            }
        }

        // An audit policy runs a procedure of the user during each load of the table, which stands in for what another session does before the keys of the loaded
        // rows are checked. loads: 1 for the first load. The table of that name counts them.
        private async Task WatchLoadsAsync(Env env, string table, string onLoad)
        {
            await env.ExecAsync("CREATE TABLE loads (n NUMBER)", "INSERT INTO loads VALUES (0)",
                $"""
                CREATE PROCEDURE watch_{table} (s VARCHAR2, t VARCHAR2, p VARCHAR2) IS
                  PRAGMA AUTONOMOUS_TRANSACTION;
                  load_number NUMBER;
                BEGIN
                  IF SYS_CONTEXT('USERENV', 'CURRENT_SQL') LIKE 'SELECT /*+ FIRST_ROWS%' THEN
                    UPDATE loads SET n = n + 1 RETURNING n INTO load_number;
                    {onLoad}
                    COMMIT;
                  END IF;
                END;
                """);
            await _fixture.RunAsSysAsync($"""
                begin
                  dbms_fga.add_policy(object_schema => '{env.User}', object_name => '{table}', policy_name => '{table}', handler_schema => '{env.User}', handler_module => 'WATCH_{table}', statement_types => 'SELECT');
                end;
                /
                """);
        }

        private const string FiveRows = "INSERT INTO @T SELECT level FROM dual CONNECT BY level <= 5";

        // Without a read-only transaction the load and the check of its keys can see two states of the table.
        [Fact]
        public async Task A_key_that_another_session_changes_during_the_load_is_loaded_again()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY)", FiveRows);
            await WatchLoadsAsync(env, table, $"IF load_number = 1 THEN UPDATE {table} SET id = 105 WHERE id = 5; END IF;");

            var body = await env.LoadAsync(table);

            Assert.True(body.GetProperty("hasPrimaryKey").GetBoolean(), body.ToString());
            Assert.Equal(["1", "2", "3", "4", "105"], ValuesOf(body).Select(row => row[0]));
            Assert.Equal(["2"], await LinesAsync(env.User, "SELECT n FROM loads"));
        }

        // One SELECT sees one state of the table, so another one would say the same.
        [Fact]
        public async Task Rows_that_show_one_key_twice_are_loaded_only_once()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER)", "INSERT INTO @T VALUES (1)", "INSERT INTO @T VALUES (1)",
                "CREATE INDEX @T_I ON @T (id)", "ALTER TABLE @T ADD CONSTRAINT @T_K PRIMARY KEY (id) USING INDEX @T_I ENABLE NOVALIDATE");
            await WatchLoadsAsync(env, table, "");

            Assert.False((await env.LoadAsync(table)).GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Equal(["1"], await LinesAsync(env.User, "SELECT n FROM loads"));
        }

        [Fact]
        public async Task Rows_stay_when_there_is_no_time_to_load_them_again()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY)", FiveRows);
            await WatchLoadsAsync(env, table, $"IF load_number = 1 THEN UPDATE {table} SET id = 105 WHERE id = 5; ELSE DBMS_SESSION.SLEEP(20); END IF;");
            await using var client = await _fixture.OpenAsync(env.User, UserPassword);
            ((OracleTableEditor)client.TableData).LimitSeconds = 8;

            var loaded = await client.TableData.GetRows(env.User, table, null, 1000, 10_000);

            Assert.False(loaded.HasPrimaryKey);
            Assert.StartsWith("These rows can't be changed here", loaded.ReadOnlyReason);
            Assert.Equal(["1", "2", "3", "4", "5"], loaded.Rows.Select(row => row.Values[0]));
        }

        // 0000-01-01, written as bytes: no text gives it back.
        [Fact]
        public async Task A_key_that_cannot_be_written_again_is_shown_and_can_be_left_out()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (d DATE PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (DATE '2026-01-05', 0)",
                "DECLARE d DATE; BEGIN DBMS_STATS.CONVERT_RAW_VALUE(HEXTORAW('64640101010101'), d); INSERT INTO @T VALUES (d, 0); COMMIT; END;");

            var body = await env.LoadAsync(table);

            Assert.Equal(2, body.GetProperty("rows").GetArrayLength());
            Assert.False(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.True((await env.LoadAsync(table, "d > DATE '2000-01-01'")).GetProperty("hasPrimaryKey").GetBoolean());
        }

        // The keys of an index-organized table's rows are checked by another kind of ROWID.
        [Fact]
        public async Task Keys_of_every_type_are_found_again_and_the_rows_can_be_changed()
        {
            await using var env = await NewEnvAsync();
            foreach (var type in new[] { "NUMBER", "FLOAT(20)", "BINARY_DOUBLE", "VARCHAR2(20)", "CHAR(5)", "NCHAR(5)", "NVARCHAR2(20)", "DATE", "TIMESTAMP(3)", "TIMESTAMP WITH LOCAL TIME ZONE",
                "INTERVAL DAY TO SECOND(2)", "INTERVAL YEAR TO MONTH", "RAW(4)" })
            {
                var value = type switch
                {
                    "DATE" => "DATE '2026-01-05' + 1/24", "TIMESTAMP(3)" or "TIMESTAMP WITH LOCAL TIME ZONE" => "TIMESTAMP '2026-01-05 10:00:00.05'",
                    "INTERVAL DAY TO SECOND(2)" => "INTERVAL '-1 02:03:04.05' DAY TO SECOND", "INTERVAL YEAR TO MONTH" => "INTERVAL '1-02' YEAR TO MONTH", "RAW(4)" => "HEXTORAW('00FF')", _ => "'12'"
                };
                foreach (var organization in new[] { "HEAP", "INDEX" })
                {
                    var table = await env.NewTableAsync($"CREATE TABLE @T (k {type} PRIMARY KEY, v NUMBER) ORGANIZATION {organization}", $"INSERT INTO @T VALUES ({value}, 0)");

                    var body = await env.LoadAsync(table);

                    Assert.True(body.GetProperty("hasPrimaryKey").GetBoolean(), type);
                    await env.SaveAsync(table, [Update([ValuesOf(body).Single()[0]!], Cell("V", "1", "0"))]);
                }
            }
        }

        // A key that was switched on without a look at the rows.
        [Fact]
        public async Task Two_rows_with_one_key_are_not_changed()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER, v NUMBER)", "INSERT INTO @T VALUES (1, 0)", "INSERT INTO @T VALUES (1, 0)", "INSERT INTO @T VALUES (2, 0)",
                "CREATE INDEX @T_I ON @T (id)", "ALTER TABLE @T ADD CONSTRAINT @T_K PRIMARY KEY (id) USING INDEX @T_I ENABLE NOVALIDATE");

            var body = await env.LoadAsync(table);

            Assert.False(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Contains("two of them show the same key", body.GetProperty("readOnlyReason").GetString());
            Assert.True((await env.LoadAsync(table, "id = 2")).GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Equal("More than one row has this key, so nothing was saved.", await env.FailAsync(table, 0, [Update(["1"], Cell("V", "1", "0"))]));
        }

        [Fact]
        public async Task The_users_rights_decide()
        {
            await using var owner = await NewEnvAsync();
            await using var env = await NewEnvAsync();
            var table = await owner.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (1, 0)");
            await owner.ExecAsync($"GRANT SELECT ON {table} TO {env.User}");
            object Body(object[]? changes) => new { database = owner.User, schema = owner.User, table, changes };

            var rows = await (await env.Session.Client.PostAsJsonAsync($"/api/tableData/rows/{env.ConnectionId}", Body(null)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal(["1", "0"], ValuesOf(rows).Single().ToList());
            var refused = await (await env.Session.Client.PostAsJsonAsync($"/api/tableData/apply/{env.ConnectionId}", Body([Update(["1"], Cell("V", "1", "0"))])).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Matches("^ORA-(01031|41900): ", refused.GetProperty("error").GetString());

            await owner.ExecAsync($"GRANT UPDATE (v) ON {table} TO {env.User}");
            var saved = await (await env.Session.Client.PostAsJsonAsync($"/api/tableData/apply/{env.ConnectionId}", Body([Update(["1"], Cell("V", "1", "0"))])).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.True(saved.GetProperty("applied").GetBoolean(), saved.ToString());
            Assert.Equal(["1"], await LinesAsync(owner.User, $"SELECT v FROM {table}"));
        }

        [Fact]
        public async Task A_view_an_unknown_table_and_another_schema_are_refused()
        {
            await using var env = await NewEnvAsync();
            await env.ExecAsync("CREATE VIEW a_view AS SELECT 1 AS id FROM dual");

            await env.RowsAsync("A_VIEW").ShouldBeAsync(HttpStatusCode.NotFound);
            await env.RowsAsync("NO_SUCH_TABLE").ShouldBeAsync(HttpStatusCode.NotFound);
            await env.ApplyAsync("A_VIEW", [Insert(Cell("ID", "1"))]).ShouldBeAsync(HttpStatusCode.NotFound);
            await env.Session.Client.PostAsJsonAsync($"/api/tableData/rows/{env.ConnectionId}", new { database = env.User, schema = "SMOKE", table = "SMOKE_ITEMS" })
                .ShouldBeAsync(HttpStatusCode.BadRequest);
        }

        // ---- Special columns, names and tables ----

        [Theory]
        [InlineData("id NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, v VARCHAR2(5) DEFAULT 'x'")]
        [InlineData("id NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, v VARCHAR2(5) DEFAULT 'x'")]
        [InlineData("twice AS (id * 2), id NUMBER DEFAULT 1 PRIMARY KEY, v VARCHAR2(5) DEFAULT 'x'")]
        public async Task An_insert_without_cells_gets_the_defaults(string columns)
        {
            await using var env = await NewEnvAsync();
            var (applied, scripted) = (await env.NewTableAsync($"CREATE TABLE @T ({columns})"), await env.NewTableAsync($"CREATE TABLE @T ({columns})"));

            await env.SaveAsync(applied, [Insert()]);
            Assert.Null(await env.RunAsync(await env.ScriptAsync(scripted, [Insert()])));

            Assert.Equal(["1 x"], await LinesAsync(env.User, $"SELECT id || ' ' || v FROM {applied}"));
            Assert.Equal(await DumpAsync(env.User, applied), await DumpAsync(env.User, scripted));
        }

        [Fact]
        public async Task Names_that_need_quoting_work_and_a_table_without_a_heap_too()
        {
            const string Table = "t :p0 'x;";
            await using var env = await NewEnvAsync();
            await env.ExecAsync($"CREATE TABLE \"{Table}\" (\":p0\" NUMBER PRIMARY KEY, \"select\" VARCHAR2(10), \"Größe\" VARCHAR2(10)) ORGANIZATION INDEX", $"INSERT INTO \"{Table}\" VALUES (1, 'v', 'w')");

            await env.SaveAsync(Table, [Update(["1"], Cell("select", "x'", "v"), Cell("Größe", ":p1", "w"))]);
            Assert.Equal(["1", "x'", ":p1"], ValuesOf(await env.LoadAsync(Table, "\":p0\" = 1")).Single().ToList());

            Assert.Null(await env.RunAsync(await env.ScriptAsync(Table, [Update(["1"], Cell("select", "y", "x'")), Insert(Cell(":p0", "2"))])));
            Assert.Equal(["y", null], ValuesOf(await env.LoadAsync(Table)).Select(row => row[1]).ToList());
        }

        // A trigger's own changes don't count.
        [Fact]
        public async Task An_update_to_the_same_value_and_a_trigger_do_not_confuse_the_count()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T VALUES (1, 0)", "INSERT INTO @T VALUES (2, 0)",
                "CREATE TABLE others AS SELECT level AS x FROM dual CONNECT BY level <= 3", "CREATE TRIGGER @T_D AFTER DELETE ON @T FOR EACH ROW BEGIN UPDATE others SET x = x + 1; END;");

            await env.SaveAsync(table, [Delete("1"), Update(["2"], Cell("V", "0", "0"))]);

            Assert.Equal(["2"], await LinesAsync(env.User, $"SELECT id FROM {table}"));
        }

        // The most that one apply takes (TableDataLimits.MaxChanges), with a round trip for each lock and each change.
        [Fact]
        public async Task A_thousand_changes_are_far_from_the_time_limit()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("CREATE TABLE @T (id NUMBER PRIMARY KEY, v NUMBER)", "INSERT INTO @T SELECT level, 0 FROM dual CONNECT BY level <= 1000");
            var clock = Stopwatch.StartNew();

            await env.SaveAsync(table, Enumerable.Range(1, 1000).Select(i => Update([i.ToString(CultureInfo.InvariantCulture)], Cell("V", "1", "0"))).ToArray());

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"Took {clock.Elapsed}.");
            Assert.Equal(["1000"], await LinesAsync(env.User, $"SELECT SUM(v) FROM {table}"));
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleTableDataTestsOnFree : OracleTableDataTests
    {
        public OracleTableDataTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleTableDataTestsOnXe : OracleTableDataTests
    {
        public OracleTableDataTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
