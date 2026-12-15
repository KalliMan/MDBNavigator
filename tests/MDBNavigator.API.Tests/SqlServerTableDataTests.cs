using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Data.SqlClient;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Edit Data on SQL Server. What a change did is always read by another connection (JsonAsync, which knows nothing of the
    // provider's code), and always for all rows: a wrong row changed is as bad as a wrong value. The tables are in a database
    // of their own, because a ledger table can't be dropped for good and a memory-optimized one needs a filegroup.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerTableDataTests
    {
        private const string Database = "edit_data";
        // May read and write, but sees masked columns masked. French: its dates are day first, its decimal sign is a comma.
        private const string FrenchUser = "edit_french", FrenchPassword = "Edit-data-1";
        // The same, but sees them as they are.
        private const string UnmaskUser = "edit_unmask";

        private readonly SqlServerAppFixture _fixture;

        public SqlServerTableDataTests(SqlServerAppFixture fixture) => _fixture = fixture;

        // ---- Helpers ----

        private sealed record Env(SqlServerTableDataTests Tests, ApiSession Session, string ConnectionId) : IDisposable
        {
            public void Dispose() => Session.Dispose();

            private Task<HttpResponseMessage> PostAsync(string action, object body) => Session.Client.PostAsJsonAsync($"/api/tableData/{action}/{ConnectionId}", body);

            public Task<HttpResponseMessage> RowsAsync(string table, string? filter = null, string schema = "dbo")
                => PostAsync("rows", new { database = Database, schema, table, filter });

            public Task<HttpResponseMessage> ApplyAsync(string table, object[] changes, string schema = "dbo", string database = Database)
                => PostAsync("apply", new { database, schema, table, changes });

            public async Task<string> ScriptAsync(string table, object[] changes, string schema = "dbo")
                => (await (await PostAsync("script", new { database = Database, schema, table, changes }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync())
                    .GetProperty("script").GetString()!;

            public async Task<JsonElement> LoadAsync(string table, string? filter = null, string schema = "dbo")
                => await (await RowsAsync(table, filter, schema).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            // Applies, and expects that it went through.
            public async Task SaveAsync(string table, object[] changes, string schema = "dbo")
            {
                var body = await (await ApplyAsync(table, changes, schema).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.True(body.GetProperty("applied").GetBoolean(), body.ToString());
                Assert.Equal(changes.Length, body.GetProperty("rowsAffected").GetInt32());
                Assert.False(body.GetProperty("mayBeSaved").GetBoolean());
            }

            // Applies, and expects that this change (0-based) fails, that the answer doesn't doubt that nothing was saved,
            // and that this is true. columns: see JsonAsync.
            public async Task<string> FailAsync(string table, int failedChange, object[] changes, string columns = "*")
            {
                var before = await Tests.JsonAsync(table, columns);
                var body = await (await ApplyAsync(table, changes).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.False(body.GetProperty("applied").GetBoolean(), body.ToString());
                Assert.Equal(0, body.GetProperty("rowsAffected").GetInt32());
                Assert.Equal(failedChange, body.GetProperty("failedChange").GetInt32());
                Assert.False(body.GetProperty("mayBeSaved").GetBoolean());
                Assert.Equal(before, await Tests.JsonAsync(table, columns));
                return body.GetProperty("error").GetString()!;
            }

            // Applies, and expects a 400 before anything was run.
            public async Task<string> RefuseAsync(string table, params object[] changes)
            {
                var before = await Tests.JsonAsync(table);
                var message = await (await ApplyAsync(table, changes).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync();
                Assert.Equal(before, await Tests.JsonAsync(table));
                return message;
            }
        }

        // A signed-in user with a connection, as sa or as another login.
        private async Task<Env> NewEnvAsync(string user = SqlServerAppFixture.SaUser, string password = SqlServerAppFixture.SaPassword)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            // First the API's connection: it makes SqlClient use its managed network code (SqlServerClient), here too.
            var connectionId = await _fixture.ConnectAsync(session);
            await RunAsync($"""
                IF DB_ID(N'{Database}') IS NULL
                BEGIN
                    CREATE DATABASE {Database};
                    ALTER DATABASE {Database} ADD FILEGROUP memory CONTAINS MEMORY_OPTIMIZED_DATA;
                    ALTER DATABASE {Database} ADD FILE (NAME = N'memory', FILENAME = N'/var/opt/mssql/data/{Database}_memory') TO FILEGROUP memory;
                    CREATE LOGIN {FrenchUser} WITH PASSWORD = N'{FrenchPassword}', DEFAULT_LANGUAGE = French;
                    EXEC (N'USE {Database}; CREATE USER {FrenchUser}; GRANT SELECT, INSERT, UPDATE, DELETE TO {FrenchUser};');
                    CREATE LOGIN {UnmaskUser} WITH PASSWORD = N'{FrenchPassword}';
                    EXEC (N'USE {Database}; CREATE USER {UnmaskUser}; GRANT SELECT, INSERT, UPDATE, DELETE, UNMASK TO {UnmaskUser};');
                END
                """, "master");
            if (user != SqlServerAppFixture.SaUser)
            {
                connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(user, password, Database));
            }
            return new Env(this, session, connectionId);
        }

        private Task<Env> NewFrenchEnvAsync() => NewEnvAsync(FrenchUser, FrenchPassword);

        // ---- The other connection ----

        private async Task<SqlConnection> OpenAsync(string database = Database, string user = SqlServerAppFixture.SaUser, string password = SqlServerAppFixture.SaPassword)
        {
            var connection = new SqlConnection(new SqlConnectionStringBuilder
            {
                DataSource = $"tcp:{_fixture.Host},{_fixture.Port}", UserID = user, Password = password, InitialCatalog = database,
                TrustServerCertificate = true, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        private static async Task<object?> RunAsync(SqlConnection connection, string sql)
        {
            await using var command = new SqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        private async Task<object?> RunAsync(string sql, string database = Database)
        {
            await using var connection = await OpenAsync(database);
            return await RunAsync(connection, sql);
        }

        // Creates a table named edit_<guid> from a script that writes @T for it. GO separates batches.
        private async Task<string> NewTableAsync(string script)
        {
            var table = $"edit_{Guid.NewGuid():N}";
            foreach (var batch in script.ReplaceLineEndings("\n").Replace("@T", table).Split("\nGO\n"))
            {
                await RunAsync(batch);
            }
            return table;
        }

        // All rows, as SQL Server itself writes them: numbers with all their digits, blanks and NULLs as they are.
        private async Task<string> JsonAsync(string table, string columns = "*")
            => await RunAsync($"SELECT (SELECT {columns} FROM {table} ORDER BY 1 FOR JSON PATH, INCLUDE_NULL_VALUES)") as string ?? "[]";

        private static string?[][] ValuesOf(JsonElement body)
            => body.GetProperty("rows").EnumerateArray()
                .Select(row => row.GetProperty("values").EnumerateArray().Select(v => v.GetString()).ToArray())
                .ToArray();

        private static object Cell(string column, string? value, string? original = null) => new { column, value, original };
        private static object Update(string[] key, params object[] cells) => new { kind = "Update", key, cells };
        private static object Insert(params object[] cells) => new { kind = "Insert", key = (string[]?)null, cells };
        private static object Delete(params string[] key) => new { kind = "Delete", key, cells = Array.Empty<object>() };

        // ---- Rows ----

        [Fact]
        public async Task Rows_describes_the_columns()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (n int IDENTITY NOT NULL, id int NOT NULL, k nvarchar(5) NOT NULL, amount decimal(10,2), made datetime2(3) DEFAULT SYSDATETIME(),
                    ok bit, total AS id * 2, data varbinary(10), v rowversion, place geography, any_value sql_variant, named sysname NULL, doc xml,
                    PRIMARY KEY (k, id));
                INSERT INTO @T (id, k, amount) VALUES (2, N'b', 12.5), (2, N'a', NULL), (1, N'b', NULL);
                """);

            var body = await env.LoadAsync(table);

            Assert.True(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("readOnlyReason").ValueKind);
            Assert.False(body.GetProperty("hasMore").GetBoolean());
            Assert.Equal(
                [
                    "n int Number - True Identity", "id int Number 2 False -", "k nvarchar(5) Text 1 False -", "amount decimal(10,2) Number - False -",
                    "made datetime2(3) DateTime - True -", "ok bit Boolean - False -", "total int Number - True Generated",
                    "data varbinary(10) Binary - False Binary", "v rowversion Binary - True Binary", "place geography Binary - False Binary",
                    "any_value sql_variant Other - False Unsupported", "named sysname Text - False -", "doc xml Text - False -",
                ],
                body.GetProperty("columns").EnumerateArray().Select(c => string.Join(' ',
                    new[] { "name", "dataTypeName", "category", "keyPosition", "hasDefault", "readOnly" }
                        .Select(name => c.GetProperty(name)).Select(v => v.ValueKind == JsonValueKind.Null ? "-" : v.ToString()))));
            // In the key's order.
            Assert.Equal(["a2", "b1", "b2"], ValuesOf(body).Select(r => r[2] + r[1]));
            Assert.Equal("12.50", ValuesOf(body)[2][3]);
        }

        [Fact]
        public async Task At_most_a_thousand_rows_come_and_long_values_are_cut()
        {
            using var env = await NewEnvAsync();
            // Row 1: one character over the limit. Row 2: the limit would split a character outside the BMP. Row 3: exactly
            // the limit.
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int PRIMARY KEY, v nvarchar(max), b varbinary(max));
                INSERT INTO @T (id) SELECT value FROM GENERATE_SERIES(1, 1001);
                UPDATE @T SET v = REPLICATE(CONVERT(nvarchar(max), N'x'), 10001), b = CONVERT(varbinary(max), REPLICATE(CONVERT(varchar(max), 'x'), 10001)) WHERE id = 1;
                UPDATE @T SET v = REPLICATE(CONVERT(nvarchar(max), N'x'), 9999) + N'😀' WHERE id = 2;
                UPDATE @T SET v = REPLICATE(CONVERT(nvarchar(max), N'x'), 9998) + N'😀' WHERE id = 3;
                """);

            var body = await env.LoadAsync(table);

            Assert.Equal(1000, body.GetProperty("rows").GetArrayLength());
            Assert.True(body.GetProperty("hasMore").GetBoolean());
            var rows = ValuesOf(body);
            Assert.Equal("1000", rows[^1][0]);
            Assert.Equal([10_000, 9_999, 10_000], rows.Take(3).Select(r => r[1]!.Length));
            Assert.Equal(["[1,2]", "[1]", ""], body.GetProperty("rows").EnumerateArray().Take(3).Select(r => r.GetProperty("cut").ToString()));
        }

        [Theory]
        [InlineData("id > 1", 2)]
        [InlineData("id = 2 -- only the second", 1)]
        [InlineData("v = 'a;)' OR [id] = 3", 1)]
        [InlineData("  ", 3)]
        public async Task A_filter_narrows_the_rows(string filter, int rows)
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v varchar(10)); INSERT INTO @T VALUES (1, 'x'), (2, 'x'), (3, 'x');");

            Assert.Equal(rows, ValuesOf(await env.LoadAsync(table, filter)).Length);
        }

        // Whatever stands in the filter, nothing but one condition may run.
        [Theory]
        [InlineData("1 = 1) DELETE FROM @T SELECT (1", "parentheses")]
        [InlineData("1 = 1) COMMIT DELETE FROM @T SELECT 1 FROM @T WHERE (1 = 1", "parentheses")]
        [InlineData("1 = 1; DELETE FROM @T", "semicolon")]
        [InlineData("1 = 1 /* ", "isn't closed")]
        [InlineData("1 = 1 DELETE FROM @T", "Incorrect syntax")]
        [InlineData("1 = 1\nGO\nDELETE FROM @T", "Incorrect syntax")]
        [InlineData("id IN (DELETE FROM @T)", "Incorrect syntax")]
        [InlineData("id IN (SELECT id FROM OPENQUERY(other, 'DELETE FROM @T SELECT 1 AS id'))", "can't have OPENQUERY")]
        [InlineData("id IN (SELECT x FROM (DELETE FROM @T OUTPUT deleted.id AS x) d)", "nested INSERT, UPDATE, DELETE")]
        [InlineData("nope = 1", "Invalid column name")]
        public async Task A_filter_cannot_run_anything_else(string filter, string message)
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY); INSERT INTO @T VALUES (1), (2);");

            var response = await env.RowsAsync(table, filter.Replace("@T", table)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains(message, await response.ErrorMessageAsync());
            Assert.Equal("""[{"id":1},{"id":2}]""", await JsonAsync(table));
        }

        // ---- Values: saved as typed, shown as saved, and the script does the same ----

        // The type, the text typed, what SQL Server then has (as JSON), and the text shown if it isn't the typed one.
        public static TheoryData<string, string, string, string?> Values => new()
        {
            { "tinyint", "255", "255", null },
            { "bigint", "-9223372036854775808", "-9223372036854775808", null },
            { "decimal(38,10)", "1234567890123456789012345678.0123456789", "1234567890123456789012345678.0123456789", null },
            { "decimal(10,2)", "-0.5", "-0.50", "-0.50" },
            { "money", "922337203685477.5807", "922337203685477.5807", null },
            { "smallmoney", "-1.5", "-1.5000", "-1.50" },
            { "float", "0.1", "1.000000000000000e-001", null },
            { "float", "3333333333333333.5", "3.333333333333334e+015", null },
            { "real", "16777216", "1.6777216e+007", null },
            { "bit", "true", "true", null },
            { "date", "2026-02-01", "\"2026-02-01\"", null },
            { "time(7)", "10:11:12.1234567", "\"10:11:12.1234567\"", null },
            // In a session of another language day and month could be swapped.
            { "datetime", "2026-02-01 10:11:12.003", "\"2026-02-01T10:11:12.003\"", null },
            { "smalldatetime", "2026-02-28 10:11:00", "\"2026-02-28T10:11:00\"", null },
            { "datetime2(7)", "2026-02-01 10:11:12.1234567", "\"2026-02-01T10:11:12.1234567\"", null },
            { "datetimeoffset(3)", "2026-02-01 10:11:12.5 +02:00", "\"2026-02-01T10:11:12.500+02:00\"", null },
            { "uniqueidentifier", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "\"6F9619FF-8B86-D011-B42D-00C04FC964FF\"", "6F9619FF-8B86-D011-B42D-00C04FC964FF" },
            { "char(5)", "ab", "\"ab   \"", "ab   " },
            { "varchar(10)", "ab  ", "\"ab  \"", null },
            { "varchar(10) COLLATE Cyrillic_General_CI_AS", "жук", "\"жук\"", null },
            { "varchar(10) COLLATE Latin1_General_100_CI_AS_SC_UTF8", "ж😀", "\"ж😀\"", null },
            { "text", "it's", "\"it's\"", null },
            { "nvarchar(20)", " жā😀 ' ", "\" жā😀 ' \"", null },
            { "nvarchar(max)", "a\\\r\nb\nc\rd\te", "\"a\\\\\\r\\nb\\nc\\rd\\te\"", null },
            { "nvarchar(max)", "", "\"\"", null },
            { "ntext", "ā", "\"ā\"", null },
            { "xml", "<a> <b>1</b>\n</a>", "\"<a> <b>1<\\/b>\\n<\\/a>\"", null },
            { "sysname", "nm", "\"nm\"", null },
        };

        [Theory]
        [MemberData(nameof(Values))]
        public async Task A_value_is_saved_as_typed_and_the_script_does_the_same(string type, string typed, string stored, string? shown)
        {
            // As a login whose language reads dates and numbers in another way.
            using var env = await NewFrenchEnvAsync();
            var create = $"CREATE TABLE @T (id int PRIMARY KEY, v {type} NULL, w {type} NULL); INSERT INTO @T (id) VALUES (1), (2);";
            var applied = await NewTableAsync(create);
            var scripted = await NewTableAsync(create);
            var columns = type is "xml" or "text" or "ntext" ? "id, CONVERT(nvarchar(max), v, 1) v, CONVERT(nvarchar(max), w, 1) w" : "*";
            object[] changes = [Update(["1"], Cell("v", typed)), Insert(Cell("id", "3"), Cell("v", typed), Cell("w", typed))];
            var expected = $$"""[{"id":1,"v":{{stored}},"w":null},{"id":2,"v":null,"w":null},{"id":3,"v":{{stored}},"w":{{stored}}}]""";

            await env.SaveAsync(applied, changes);

            Assert.Equal(expected, await JsonAsync(applied, columns));
            var loaded = ValuesOf(await env.LoadAsync(applied))[0][1];
            Assert.Equal(shown ?? typed, loaded);

            // The script, run by hand in a French session, with the line breaks a Windows clipboard gives it.
            var script = await env.ScriptAsync(scripted, changes);
            await using (var french = await OpenAsync(user: FrenchUser, password: FrenchPassword))
            {
                await RunAsync(french, script.Replace("\n", "\r\n"));
            }
            Assert.Equal(expected, await JsonAsync(scripted, columns));

            // What is shown is taken as the old value, and as a new one.
            await env.SaveAsync(applied, [Update(["1"], Cell("v", null, loaded), Cell("w", loaded))]);
            Assert.Equal($$"""[{"id":1,"v":null,"w":{{stored}}},{"id":2,"v":null,"w":null},{"id":3,"v":{{stored}},"w":{{stored}}}]""", await JsonAsync(applied, columns));
        }

        // SQL Server reads some texts of a float as the number next to it ('7E22', '38215114941865100'). So many numbers are
        // saved both ways, and compared bit by bit.
        [Theory]
        [InlineData("float")]
        [InlineData("real")]
        public async Task A_float_is_saved_as_exactly_the_number_typed(string type)
        {
            using var env = await NewEnvAsync();
            var random = new Random(28);
            double Parse(string text) => type == "real" ? float.Parse(text, CultureInfo.InvariantCulture) : double.Parse(text, CultureInfo.InvariantCulture);
            var (digits, max) = type == "real" ? (8, 30) : (16, 290);
            // Every power of ten with one to three digits before it, whole numbers with zeros at the end, and any.
            double[] numbers =
            [
                .. Enumerable.Range(-30, 61).Select(e => Parse($"{random.Next(1, 1000)}E{e}")),
                .. Enumerable.Range(0, 300).Select(_ => Parse($"{random.NextInt64((long)Math.Pow(10, digits - 2), (long)Math.Pow(10, digits - 1))}00")),
                .. Enumerable.Range(0, 139).Select(_ => Parse($"-{random.NextInt64((long)Math.Pow(10, digits))}E{random.Next(-max, max - digits)}")),
            ];
            var changes = numbers.Select((number, i) => Insert(Cell("id", $"{i}"),
                Cell("v", type == "real" ? ((float)number).ToString("R", CultureInfo.InvariantCulture) : number.ToString("R", CultureInfo.InvariantCulture)))).ToArray();
            var applied = await NewTableAsync($"CREATE TABLE @T (id int PRIMARY KEY, v {type});");
            var scripted = await NewTableAsync($"CREATE TABLE @T (id int PRIMARY KEY, v {type});");

            await env.SaveAsync(applied, changes);
            await RunAsync(await env.ScriptAsync(scripted, changes));

            foreach (var table in new[] { applied, scripted })
            {
                await using var connection = await OpenAsync();
                await using var command = new SqlCommand($"SELECT CONVERT(float, v) FROM {table} ORDER BY id", connection);
                await using var reader = await command.ExecuteReaderAsync();
                var saved = new List<double>();
                while (await reader.ReadAsync())
                {
                    saved.Add(reader.GetDouble(0));
                }
                Assert.Equal(numbers, saved);
            }
        }

        // SQL Server gives up on a text put together from more than about 3,000 pieces, so the script doesn't do that.
        [Fact]
        public async Task A_text_with_very_many_lines_is_saved_and_the_script_does_the_same()
        {
            using var env = await NewEnvAsync();
            // The second key has the sign the script writes for the first one's line break.
            const string create = "CREATE TABLE @T (k nvarchar(5) COLLATE Latin1_General_BIN2 PRIMARY KEY, v nvarchar(max)); INSERT INTO @T VALUES (N'a' + NCHAR(10), N''), (N'a␊', N'');";
            var text = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"{i}\r\n"));
            object[] changes = [Update(["a\n"], Cell("v", text, ""))];

            var applied = await NewTableAsync(create);
            await env.SaveAsync(applied, changes);
            var scripted = await NewTableAsync(create);
            await RunAsync((await env.ScriptAsync(scripted, changes)).Replace("\n", "\r\n"));

            foreach (var table in new[] { applied, scripted })
            {
                Assert.Equal(text, await RunAsync($"SELECT v FROM {table} WHERE k = N'a' + NCHAR(10)"));
                Assert.Equal("", await RunAsync($"SELECT v FROM {table} WHERE k = N'a␊'"));
            }
        }

        [Theory]
        [InlineData("int", "", "whole number")]
        [InlineData("decimal(10,2)", "12.345", "keeps 2 decimal places")]
        [InlineData("money", "1,5", "with a point")]
        [InlineData("float", "9007199254740993", "keeps about 15 digits")]
        [InlineData("datetime", "01/02/2026", "is written like")]
        [InlineData("datetime", "2026-02-01 10:00:00.005", "steps")]
        [InlineData("datetime2(0)", "2026-02-01 10:00:00 +02:00", "offset would be lost")]
        [InlineData("varchar(3)", "abc ", "4 characters, more than varchar(3)")]
        [InlineData("varchar(10) COLLATE Cyrillic_General_CI_AS", "жā", "don't exist in the column's character set")]
        [InlineData("varchar(10) COLLATE Latin1_General_CI_AS", "Ł", "don't exist in the column's character set")]
        [InlineData("varchar(5) COLLATE Latin1_General_100_CI_AS_SC_UTF8", "жжж", "6 bytes, more than varchar(5)")]
        public async Task A_value_SQL_Server_would_change_is_refused(string type, string typed, string problem)
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync($"CREATE TABLE @T (id int PRIMARY KEY, v {type}); INSERT INTO @T (id) VALUES (1), (2);");

            // The first change is fine; it must not stay either.
            var message = await env.RefuseAsync(table, Insert(Cell("id", "3")), Update(["1"], Cell("v", typed)));

            Assert.StartsWith("Change 2: the value for \"v\" can't be saved as it was typed: ", message);
            Assert.Contains(problem, message);
        }

        // ---- The right row ----

        // Two keys that are hard to tell apart; the row of the second one is changed.
        [Theory]
        [InlineData("nvarchar(10) COLLATE Latin1_General_CI_AS", "N'resume'", "N'résumé'", "résumé")]
        [InlineData("varchar(10) COLLATE Cyrillic_General_CI_AS", "N'жа'", "N'жук'", "жук")]
        [InlineData("varchar(10) COLLATE Latin1_General_CS_AS", "'a'", "'A'", "A")]
        [InlineData("char(5)", "'a'", "'ab'", "ab   ")]
        [InlineData("float", "0.1", "CONVERT(float, 1E16) / 3", "3333333333333333.5")]
        [InlineData("float", "-4.8022541348167496E+016", "-4.8022541348167504E+016", "-48022541348167500")]
        [InlineData("real", "0.1", "0.1000001", "0.1000001")]
        [InlineData("datetime", "'2026-02-01T10:00:00.003'", "'2026-02-01T10:00:00.007'", "2026-02-01 10:00:00.007")]
        [InlineData("datetimeoffset(0)", "'2026-02-01T10:00:00+02:00'", "'2026-02-01T10:00:00+01:00'", "2026-02-01 10:00:00 +01:00")]
        [InlineData("varbinary(10)", "0x0001", "0x01", "0x01")]
        [InlineData("hierarchyid", "'/1/'", "'/2/'", "0x68")]
        [InlineData("uniqueidentifier", "'00000000-0000-0000-0000-000000000001'", "'00000000-0000-0000-0000-000000000002'", "00000000-0000-0000-0000-000000000002")]
        public async Task The_row_with_exactly_this_key_is_changed(string type, string other, string key, string shown)
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync($"CREATE TABLE @T (k {type} PRIMARY KEY, v int, other bit); INSERT INTO @T VALUES ({other}, 1, 1), ({key}, 1, 0);");
            Assert.Contains(shown, ValuesOf(await env.LoadAsync(table)).Select(r => r[0]));

            await env.SaveAsync(table, [Update([shown], Cell("v", "2", "1"))]);
            Assert.Equal("""[{"other":false,"v":2},{"other":true,"v":1}]""", await JsonAsync(table, "other, v"));

            await env.SaveAsync(table, [Delete(shown)]);
            Assert.Equal("""[{"other":true,"v":1}]""", await JsonAsync(table, "other, v"));
        }

        // Somebody has deleted the row and added one whose key SQL Server calls equal: that is not the row the user saw.
        [Theory]
        [InlineData("nvarchar(10) COLLATE Latin1_General_CI_AI", "é", "N'E'")]
        [InlineData("varchar(10)", "a", "'a '")]
        [InlineData("datetimeoffset(0)", "2026-02-01 10:00:00 +02:00", "'2026-02-01T09:00:00+01:00'")]
        [InlineData("varbinary(10)", "0x01", "0x0100")]
        public async Task A_row_with_an_equal_but_different_key_is_left_alone(string type, string shown, string key)
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync($"CREATE TABLE @T (k {type} PRIMARY KEY, v int); INSERT INTO @T VALUES ({key}, 1);");

            Assert.Contains("changed or deleted since it was loaded", await env.FailAsync(table, 0, [Update([shown], Cell("v", "2", "1"))]));
            Assert.Contains("changed or deleted since it was loaded", await env.FailAsync(table, 0, [Delete(shown)]));
        }

        // Also when SQL Server calls the other one's value equal to the loaded one.
        [Theory]
        [InlineData("nvarchar(10)", "abc", "N'ABC'")]
        [InlineData("nvarchar(10)", "abc", "N'abc '")]
        [InlineData("varchar(10)", "abc", "'Abc'")]
        [InlineData("text", "abc", "'abcd'")]
        [InlineData("xml", "<a/>", "'<a>1</a>'")]
        [InlineData("datetimeoffset(0)", "2026-02-01 10:00:00 +02:00", "'2026-02-01T09:00:00+01:00'")]
        [InlineData("int", "1", "NULL")]
        [InlineData("int", null, "0")]
        public async Task Somebody_elses_change_is_never_overwritten(string type, string? loaded, string theirs)
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync($"CREATE TABLE @T (id int PRIMARY KEY, v {type} NULL, n int); INSERT INTO @T VALUES (1, {theirs}, 1), (2, NULL, 2);");

            var error = await env.FailAsync(table, 1,
                [Update(["2"], Cell("n", "3", "2")), Update(["1"], Cell("v", null, loaded), Cell("n", "9", "1"))], "id, CONVERT(nvarchar(max), v) v, n");

            Assert.Equal("The row was changed or deleted since it was loaded. Nothing was saved; reload and try again.", error);
        }

        // The other session is still at it: the apply waits for its lock, and then sees what it saved.
        [Fact]
        public async Task A_change_that_is_being_made_is_waited_for_and_not_overwritten()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 1), (2, 2);");
            await using var other = await OpenAsync();
            await RunAsync(other, $"BEGIN TRANSACTION; UPDATE {table} SET v = 10 WHERE id = 1;");

            var apply = env.ApplyAsync(table, [Update(["2"], Cell("v", "20", "2")), Update(["1"], Cell("v", "11", "1"))]);
            await WaitForBlockedAsync(other);
            // It can wait long: its temporary table must not lock tempdb's catalog for others.
            await RunAsync("SET LOCK_TIMEOUT 2000; SELECT COUNT(*) FROM tempdb.sys.columns");
            await RunAsync(other, "COMMIT;");

            var body = await (await apply.ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal(1, body.GetProperty("failedChange").GetInt32());
            Assert.Equal("""[{"id":1,"v":10},{"id":2,"v":2}]""", await JsonAsync(table));
        }

        // Waits until some session waits for this one; returns its number.
        private static async Task<short> WaitForBlockedAsync(SqlConnection blocker)
        {
            for (var i = 0; i < 100; i++)
            {
                if (await RunAsync(blocker, "SELECT session_id FROM sys.dm_exec_requests WHERE blocking_session_id = @@SPID") is short session)
                {
                    return session;
                }
                await Task.Delay(100);
            }
            throw new TimeoutException("Nothing waited for the lock.");
        }

        // ---- All or nothing ----

        [Fact]
        public async Task Deletes_run_first_then_updates_then_inserts()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int UNIQUE); INSERT INTO @T VALUES (1, 1), (2, 2), (3, 3);");

            await env.SaveAsync(table, [Insert(Cell("id", "1"), Cell("v", "2")), Update(["2"], Cell("id", "4", "2"), Cell("v", "1", "2")), Delete("1")]);

            Assert.Equal("""[{"id":1,"v":2},{"id":3,"v":3},{"id":4,"v":1}]""", await JsonAsync(table));
            // A key that another change looks for.
            Assert.Contains("Apply one of the two first", await env.RefuseAsync(table, Update(["1"], Cell("id", "3", "1")), Update(["3"], Cell("id", "9", "3"))));
        }

        // The first change is fine, the second one isn't: nothing stays. The message is SQL Server's own.
        [Theory]
        [InlineData("v", "5", "1", "CHECK constraint")]
        [InlineData("v", null, "1", "does not allow nulls")]
        [InlineData("u", "1", "2", "duplicate key")]
        [InlineData("p", "9", "1", "FOREIGN KEY")]
        [InlineData("v", "3", "1", "Three is not allowed")]
        [InlineData("v", "4", "1", "The transaction ended in the trigger")]
        public async Task What_the_database_refuses_undoes_everything(string column, string? value, string original, string message)
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int PRIMARY KEY, v int NOT NULL CHECK (v <> 5), u int UNIQUE, p int REFERENCES @T (id));
                INSERT INTO @T VALUES (1, 1, 1, NULL), (2, 1, 2, 1);
                GO
                CREATE TRIGGER @T_trigger ON @T AFTER UPDATE AS
                BEGIN
                    IF EXISTS (SELECT 1 FROM inserted WHERE v = 3) RAISERROR('Three is not allowed', 16, 1);
                    IF EXISTS (SELECT 1 FROM inserted WHERE v = 4) ROLLBACK;
                END
                """);

            Assert.Contains(message, await env.FailAsync(table, 1, [Update(["1"], Cell("v", "7", "1")), Update(["2"], Cell(column, value, original))]));
        }

        // @@ROWCOUNT is the statement's own count; a trigger's statements, results, messages and NOCOUNT don't change it.
        [Fact]
        public async Task A_trigger_that_changes_other_rows_does_not_confuse_the_count()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int PRIMARY KEY, v int); CREATE TABLE @T_log (id int IDENTITY PRIMARY KEY, n int);
                INSERT INTO @T VALUES (1, 1), (2, 2);
                GO
                CREATE TRIGGER @T_trigger ON @T AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON; SELECT N'from the trigger'; PRINT N'hello';
                    INSERT INTO @T_log (n) SELECT value FROM GENERATE_SERIES(1, 5);
                    UPDATE @T_log SET n = 0;
                END
                """);

            await env.SaveAsync(table, [Update(["1"], Cell("v", "9", "1")), Delete("2"), Insert(Cell("id", "3"))]);

            Assert.Equal("""[{"id":1,"v":9},{"id":3,"v":null}]""", await JsonAsync(table));
        }

        // A COMMIT in a trigger saves nothing by itself: still all of the changes or none.
        [Theory]
        [InlineData("COMMIT")]
        [InlineData("COMMIT; BEGIN TRANSACTION")]
        public async Task A_trigger_that_commits_does_not_save_a_part(string inTrigger)
        {
            using var env = await NewEnvAsync();
            var table = await NewTriggerTableAsync(inTrigger);

            // The second change was loaded with another value than the row has.
            await env.FailAsync(table, 1, [Update(["1"], Cell("v", "9", "1")), Update(["2"], Cell("v", "9", "8"))]);
            await env.SaveAsync(table, [Update(["1"], Cell("v", "9", "1")), Update(["2"], Cell("v", "9", "2"))]);

            Assert.Equal("""[{"id":1,"v":9},{"id":2,"v":9}]""", await JsonAsync(table));
        }

        // Nothing can stop a trigger that commits until no transaction is left. Then the answer says that something may be saved.
        [Fact]
        public async Task A_trigger_that_commits_everything_is_reported()
        {
            using var env = await NewEnvAsync();
            var table = await NewTriggerTableAsync("WHILE @@trancount > 0 COMMIT; BEGIN TRANSACTION");

            var body = await (await env.ApplyAsync(table, [Update(["1"], Cell("v", "9", "1")), Update(["2"], Cell("v", "9", "8"))])
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            AssertMayBeSaved(body, 1);
            Assert.Equal("The row was changed or deleted since it was loaded", body.GetProperty("error").GetString());
            Assert.Equal("""[{"id":1,"v":9},{"id":2,"v":2}]""", await JsonAsync(table));
        }

        // The trigger commits what it finds for row 1, and rolls back for the other rows: the earlier changes are saved, and
        // the marker of the guard is permanent after that. A later rollback must not be taken for a success because of it.
        // (@@trancount in lower case: the helper replaces @T, also in @@TRANCOUNT.)
        [Fact]
        public async Task A_rollback_after_a_trigger_has_committed_is_not_reported_as_saved()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 1), (2, 2), (3, 3);
                GO
                CREATE TRIGGER @T_trigger ON @T AFTER UPDATE AS
                BEGIN
                    IF EXISTS (SELECT 1 FROM inserted WHERE id = 1) BEGIN WHILE @@trancount > 0 COMMIT; BEGIN TRANSACTION; END
                    ELSE BEGIN ROLLBACK; BEGIN TRANSACTION; END
                END
                """);

            var body = await (await env.ApplyAsync(table, [Delete("3"), Update(["1"], Cell("v", "9", "1")), Update(["2"], Cell("v", "9", "2"))])
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            AssertMayBeSaved(body, 2);
            // Not "nothing was saved": the first two changes were committed by the trigger.
            Assert.Equal("A trigger rolled this change back.", body.GetProperty("error").GetString());
            Assert.Equal("""[{"id":1,"v":9},{"id":2,"v":2}]""", await JsonAsync(table));
        }

        // Nothing is saved then, also when the trigger starts a transaction of its own and the statement seems to have worked.
        // That transaction must not stay open on the pooled connection: its lock would keep others out of the log.
        [Theory]
        [InlineData("ROLLBACK")]
        [InlineData("ROLLBACK; BEGIN TRANSACTION; INSERT INTO @T_log VALUES (1)")]
        public async Task A_trigger_that_rolls_back_is_reported_and_leaves_nothing_open(string inTrigger)
        {
            using var env = await NewEnvAsync();
            var table = await NewTriggerTableAsync(inTrigger);

            var error = await env.FailAsync(table, 1, [Delete("2"), Update(["1"], Cell("v", "9", "1"))]);

            Assert.EndsWith("A trigger rolled the changes back, so nothing was saved, except what the trigger itself did after that.", error);
            Assert.Equal("[]", await JsonAsync(table + "_log"));
        }

        private Task<string> NewTriggerTableAsync(string inTrigger) => NewTableAsync($"""
            CREATE TABLE @T (id int PRIMARY KEY, v int); CREATE TABLE @T_log (n int); INSERT INTO @T VALUES (1, 1), (2, 2);
            GO
            CREATE TRIGGER @T_trigger ON @T AFTER UPDATE AS BEGIN {inTrigger}; END
            """);

        private static void AssertMayBeSaved(JsonElement body, int? failedChange)
        {
            Assert.False(body.GetProperty("applied").GetBoolean(), body.ToString());
            Assert.True(body.GetProperty("mayBeSaved").GetBoolean(), body.ToString());
            Assert.Equal(failedChange, body.GetProperty("failedChange") is { ValueKind: JsonValueKind.Number } number ? number.GetInt32() : null);
            Assert.DoesNotContain("nothing was saved", body.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task A_row_the_table_silently_drops_is_not_reported_as_saved()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY WITH (IGNORE_DUP_KEY = ON), v int); INSERT INTO @T VALUES (1, 1);");

            Assert.Contains("did not take the new row", await env.FailAsync(table, 1, [Insert(Cell("id", "2")), Insert(Cell("id", "1"), Cell("v", "9"))]));
        }

        // The script can be run by hand: it stops at the same place, and saves nothing.
        [Fact]
        public async Task The_script_stops_and_undoes_everything_when_a_row_has_changed()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v nvarchar(10)); INSERT INTO @T VALUES (1, N'a'), (2, N'b');");
            var script = await env.ScriptAsync(table, [Update(["1"], Cell("v", "x", "a")), Update(["2"], Cell("v", "x", "b"))]);
            await RunAsync($"UPDATE {table} SET v = N'B' WHERE id = 2");

            var error = await Assert.ThrowsAsync<SqlException>(() => RunAsync(script));

            Assert.Equal("Change 2: The row was changed or deleted since it was loaded.", error.Message);
            Assert.Equal("""[{"id":1,"v":"a"},{"id":2,"v":"B"}]""", await JsonAsync(table));
        }

        [Fact]
        public async Task An_INSTEAD_OF_trigger_decides_what_is_saved_and_the_script_says_so()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 1), (2, 2);
                GO
                CREATE TRIGGER @T_instead ON @T INSTEAD OF INSERT AS BEGIN INSERT INTO @T SELECT id, v + 1 FROM inserted; END
                """);
            object[] changes = [Delete("1"), Insert(Cell("id", "3"), Cell("v", "1"))];

            Assert.Contains("-- The table has a trigger that runs instead of a statement and decides what is saved.", await env.ScriptAsync(table, changes));
            await env.SaveAsync(table, changes);

            Assert.Equal("""[{"id":2,"v":2},{"id":3,"v":2}]""", await JsonAsync(table));
        }

        // ---- When the server gives up, or doesn't answer ----

        [Fact]
        public async Task The_victim_of_a_deadlock_saves_nothing()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 1), (2, 2);");
            await using var other = await OpenAsync();
            await RunAsync(other, $"SET DEADLOCK_PRIORITY HIGH; BEGIN TRANSACTION; UPDATE {table} SET v = 20 WHERE id = 2;");

            var apply = env.ApplyAsync(table, [Update(["1"], Cell("v", "10", "1")), Update(["2"], Cell("v", "30", "2"))]);
            await WaitForBlockedAsync(other);
            await RunAsync(other, $"UPDATE {table} SET v = 5 WHERE id = 1; COMMIT;");

            var body = await (await apply.ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.StartsWith("Msg 1205,", body.GetProperty("error").GetString());
            Assert.Equal(1, body.GetProperty("failedChange").GetInt32());
            Assert.False(body.GetProperty("mayBeSaved").GetBoolean());
            Assert.Equal("""[{"id":1,"v":5},{"id":2,"v":20}]""", await JsonAsync(table));
        }

        // Nobody can ask the server any more, so the answer doesn't claim that nothing was saved.
        [Fact]
        public async Task A_session_that_is_ended_while_it_waits_is_reported_as_open()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int); INSERT INTO @T VALUES (1, 1), (2, 2);");
            await using var other = await OpenAsync();
            await RunAsync(other, $"BEGIN TRANSACTION; UPDATE {table} SET v = v WHERE id = 2;");

            var apply = env.ApplyAsync(table, [Update(["1"], Cell("v", "10", "1")), Update(["2"], Cell("v", "20", "2"))]);
            await RunAsync($"KILL {await WaitForBlockedAsync(other)}", "master");
            AssertMayBeSaved(await (await apply.ShouldBeAsync(HttpStatusCode.OK)).JsonAsync(), 1);
            await RunAsync(other, "ROLLBACK;");

            Assert.Equal("""[{"id":1,"v":1},{"id":2,"v":2}]""", await JsonAsync(table));
        }

        // The commit was sent, and no answer comes: here because the database is frozen for a backup. It is saved all the
        // same, once the database writes again. Takes as long as the commit may (SqlServerGuardedTransaction).
        [Fact]
        public async Task A_commit_without_an_answer_is_reported_as_open()
        {
            const string database = "edit_frozen";
            using var env = await NewEnvAsync();
            await RunAsync($"DROP DATABASE IF EXISTS {database}; CREATE DATABASE {database};", "master");
            await RunAsync("CREATE TABLE t (id int PRIMARY KEY, v int); INSERT INTO t VALUES (1, 1), (2, 2);", database);
            await using var other = await OpenAsync(database);
            await RunAsync(other, "BEGIN TRANSACTION; SELECT v FROM t WITH (UPDLOCK, HOLDLOCK);");

            // Frozen only while the apply waits for the lock: reading the catalog can write too (statistics).
            var apply = env.ApplyAsync("t", [Update(["1"], Cell("v", "10", "1"))], database: database);
            await WaitForBlockedAsync(other);
            await using (var backup = await OpenAsync("master"))
            {
                await RunAsync(backup, $"ALTER DATABASE {database} SET SUSPEND_FOR_SNAPSHOT_BACKUP = ON");
                try
                {
                    await RunAsync(other, "ROLLBACK;");
                    var body = await (await apply.ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                    AssertMayBeSaved(body, null);
                    Assert.Equal("SQL Server didn't confirm in time that it saved the changes.", body.GetProperty("error").GetString());
                }
                finally
                {
                    // Also when an assertion fails: a frozen database would block the next run.
                    await RunAsync(backup, $"ALTER DATABASE {database} SET SUSPEND_FOR_SNAPSHOT_BACKUP = OFF");
                }
            }

            Assert.Equal("""[{"id":1,"v":10},{"id":2,"v":2}]""", await RunAsync("SELECT (SELECT * FROM t ORDER BY id FOR JSON PATH)", database));
        }

        // ---- Tables and columns that can't be changed, or only in part ----

        // reason null: the UI says that there is no primary key. user: who looks.
        [Theory]
        [InlineData(SqlServerAppFixture.SaUser, "CREATE TABLE @T (a int NOT NULL UNIQUE, b int); INSERT INTO @T VALUES (0, 1);", null)]
        [InlineData(SqlServerAppFixture.SaUser, "CREATE TABLE @T (a int NOT NULL CONSTRAINT @T_pk PRIMARY KEY NONCLUSTERED, b int); ALTER INDEX @T_pk ON @T DISABLE; INSERT INTO @T VALUES (0, 1), (0, 1);", null)]
        [InlineData(SqlServerAppFixture.SaUser, "CREATE TABLE @T (a sql_variant PRIMARY KEY, b int); INSERT INTO @T VALUES (0, 1);", "has the type sql_variant")]
        // The login sees 0 in every row, and one row really has it.
        [InlineData(FrenchUser, "CREATE TABLE @T (a int MASKED WITH (FUNCTION = 'default()') PRIMARY KEY, b int); INSERT INTO @T VALUES (0, 1), (5, 1);", "is masked for this login")]
        // May see masked values in the database, but not in this table.
        [InlineData(UnmaskUser, "CREATE TABLE @T (a int MASKED WITH (FUNCTION = 'default()') PRIMARY KEY, b int); INSERT INTO @T VALUES (0, 1), (5, 1); DENY UNMASK ON @T TO edit_unmask;", "is masked for this login")]
        // The key itself isn't marked as masked, but shows 0 too.
        [InlineData(FrenchUser, "CREATE TABLE @T (secret int MASKED WITH (FUNCTION = 'default()') NOT NULL, a AS secret PERSISTED PRIMARY KEY, b int); INSERT INTO @T (secret, b) VALUES (0, 1), (5, 1);", "is masked for this login")]
        public async Task A_table_whose_rows_cannot_be_told_apart_is_read_only(string user, string script, string? reason)
        {
            using var env = await NewEnvAsync(user, user == SqlServerAppFixture.SaUser ? SqlServerAppFixture.SaPassword : FrenchPassword);
            var table = await NewTableAsync(script);

            var body = await env.LoadAsync(table);

            Assert.False(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Equal(reason is null, body.GetProperty("readOnlyReason").ValueKind == JsonValueKind.Null);
            Assert.Contains(reason ?? "", body.GetProperty("readOnlyReason").GetString() ?? "");
            Assert.Contains(reason ?? "no primary key", await env.RefuseAsync(table, Update(["0"], Cell("b", "9", "1"))));
        }

        // Two keys that are shown as one text: an update or a delete by it could take the other row.
        [Theory]
        [InlineData("nvarchar(5) COLLATE Latin1_General_BIN2", "NCHAR(0xD83D)", "NCHAR(0xFFFD)")]
        [InlineData("varchar(5) COLLATE Japanese_BIN", "0x81E0", "0x8790")]
        public async Task Rows_with_a_key_that_reads_like_another_one_cannot_be_changed(string type, string key, string other)
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync($"CREATE TABLE @T (k {type} PRIMARY KEY, v int); INSERT INTO @T SELECT {key}, 1; INSERT INTO @T SELECT {other}, 2; INSERT INTO @T VALUES ('z', 3);");

            var body = await env.LoadAsync(table);

            Assert.Single(ValuesOf(body).Select(row => row[0]).Where(k => k != "z").Distinct());
            Assert.False(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Contains("reads like another one", body.GetProperty("readOnlyReason").GetString());
            // Without those rows the others can be changed, as the text says.
            Assert.True((await env.LoadAsync(table, "k = 'z'")).GetProperty("hasPrimaryKey").GetBoolean());
            await env.SaveAsync(table, [Update(["z"], Cell("v", "4", "3"))]);
            Assert.Equal("""[{"v":1},{"v":2},{"v":4}]""", await JsonAsync(table, "v"));
        }

        [Fact]
        public async Task A_table_without_columns_of_its_own_says_so()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T AS EDGE;");

            var body = await env.LoadAsync(table);

            Assert.Equal(0, body.GetProperty("columns").GetArrayLength());
            Assert.Contains("no columns besides those SQL Server adds", body.GetProperty("readOnlyReason").GetString());
        }

        [Fact]
        public async Task An_unknown_table_or_a_view_is_not_found()
        {
            using var env = await NewEnvAsync();
            await RunAsync("CREATE OR ALTER VIEW dbo.edit_view AS SELECT 1 AS id");

            await env.RowsAsync("edit_view").ShouldBeAsync(HttpStatusCode.NotFound);
            await env.RowsAsync("no_such_table").ShouldBeAsync(HttpStatusCode.NotFound);
            await env.ApplyAsync("edit_view", [Insert(Cell("id", "1"))]).ShouldBeAsync(HttpStatusCode.NotFound);
        }

        // What is shown isn't the value, so it must not be written back; the rest of the row can be changed.
        [Fact]
        public async Task A_masked_column_is_read_only_for_a_login_that_sees_the_mask()
        {
            using var env = await NewEnvAsync();
            using var french = await NewFrenchEnvAsync();
            var table = await NewTableAsync("""
                CREATE TABLE @T (id int PRIMARY KEY, mail nvarchar(50) MASKED WITH (FUNCTION = 'email()'), v int);
                INSERT INTO @T VALUES (1, N'ana@example.test', 1), (2, N'bo@example.test', 2);
                """);

            var masked = await french.LoadAsync(table);
            Assert.Equal("Hidden", masked.GetProperty("columns")[1].GetProperty("readOnly").GetString());
            Assert.DoesNotContain("ana@", masked.ToString());
            Assert.Contains("hidden from this login", await french.RefuseAsync(table, Update(["1"], Cell("mail", "x", ValuesOf(masked)[0][1]))));
            await french.SaveAsync(table, [Update(["1"], Cell("v", "9", "1"))]);

            Assert.Equal(JsonValueKind.Null, (await env.LoadAsync(table)).GetProperty("columns")[1].GetProperty("readOnly").ValueKind);
            Assert.Equal("""[{"id":1,"mail":"ana@example.test","v":9},{"id":2,"mail":"bo@example.test","v":2}]""", await JsonAsync(table));
        }

        [Theory]
        [InlineData("CREATE TABLE @T (id int PRIMARY KEY NONCLUSTERED, v int) WITH (MEMORY_OPTIMIZED = ON);")]
        [InlineData("CREATE TABLE @T (id int PRIMARY KEY, v int, a datetime2 GENERATED ALWAYS AS ROW START, b datetime2 GENERATED ALWAYS AS ROW END, PERIOD FOR SYSTEM_TIME (a, b)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.@T_history));")]
        [InlineData("CREATE TABLE @T (id int PRIMARY KEY, v int) WITH (SYSTEM_VERSIONING = ON, LEDGER = ON);")]
        [InlineData("CREATE TABLE @T (id int PRIMARY KEY, v int) AS NODE;")]
        [InlineData("CREATE TABLE @T (id int PRIMARY KEY, v int SPARSE, w int SPARSE, everything xml COLUMN_SET FOR ALL_SPARSE_COLUMNS);")]
        public async Task Special_tables_can_be_changed(string create)
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync(create + "\nGO\nINSERT INTO @T (id, v) VALUES (1, 1), (2, 2);");
            Assert.Equal(2, (await env.LoadAsync(table)).GetProperty("rows").GetArrayLength());

            await env.SaveAsync(table, [Update(["1"], Cell("v", "9", "1")), Delete("2"), Insert(Cell("id", "3"), Cell("v", null))]);

            Assert.Equal("""[{"id":1,"v":9},{"id":3,"v":null}]""", await JsonAsync(table, "id, v"));
            // Their script runs too.
            await RunAsync(await env.ScriptAsync(table, [Update(["3"], Cell("v", "4"))]));
            Assert.Equal("""[{"id":1,"v":9},{"id":3,"v":4}]""", await JsonAsync(table, "id, v"));
            if (create.Contains("_history"))
            {
                Assert.Equal("""[{"id":1,"v":1},{"id":2,"v":2},{"id":3,"v":null}]""", await JsonAsync(table + "_history", "id, v"));
            }
        }

        [Fact]
        public async Task An_append_only_ledger_table_takes_new_rows_only()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int) WITH (LEDGER = ON (APPEND_ONLY = ON));");

            await env.SaveAsync(table, [Insert(Cell("id", "1"), Cell("v", "1"))]);
            foreach (var change in new[] { Update(["1"], Cell("v", "2", "1")), Delete("1") })
            {
                Assert.StartsWith("Msg 37359,", await env.FailAsync(table, 1, [Insert(Cell("id", "2")), change], "id, v"));
            }
            Assert.Equal("""[{"id":1,"v":1}]""", await JsonAsync(table, "id, v"));
        }

        [Fact]
        public async Task An_insert_without_cells_gets_the_defaults()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int IDENTITY(7, 1) PRIMARY KEY, v nvarchar(10) DEFAULT N'dflt', w nvarchar(10) DEFAULT N'x');");

            await env.SaveAsync(table, [Insert(), Insert(Cell("v", null), Cell("w", ""))]);

            Assert.Equal("""[{"id":7,"v":"dflt","w":"x"},{"id":8,"v":null,"w":""}]""", await JsonAsync(table));
            Assert.Contains("it is an identity column", await env.RefuseAsync(table, Insert(Cell("id", "100"))));
        }

        [Fact]
        public async Task The_login_needs_the_right_to_change()
        {
            using var french = await NewFrenchEnvAsync();
            var table = await NewTableAsync($"CREATE TABLE @T (id int PRIMARY KEY, v int, w int); INSERT INTO @T VALUES (1, 1, 1); DENY UPDATE ON @T (w) TO {FrenchUser};");

            // Msg 230 is the refusal for one column; its text is in the login's language.
            Assert.StartsWith("Msg 230,", await french.FailAsync(table, 1, [Update(["1"], Cell("v", "2", "1")), Update(["1"], Cell("w", "2", "1"))]));
        }

        [Fact]
        public async Task Names_that_need_quoting_work()
        {
            using var env = await NewEnvAsync();
            var schema = $"Edit 'Q]\" {Guid.NewGuid():N}";
            var quotedSchema = "[" + schema.Replace("]", "]]") + "]";
            var quoted = quotedSchema + ".[Mixed ]]Case]";
            await RunAsync($"CREATE SCHEMA {quotedSchema}");
            await RunAsync($"CREATE TABLE {quoted} ([Order ]]Id] int PRIMARY KEY, [a'b] nvarchar(10)); INSERT INTO {quoted} VALUES (1, N'a'), (2, N'b');");

            await env.SaveAsync("Mixed ]Case", [Update(["1"], Cell("a'b", "x", "a"))], schema);
            await RunAsync(await env.ScriptAsync("Mixed ]Case", [Update(["2"], Cell("a'b", "y", "b"))], schema));

            Assert.Equal("""[{"k":1,"v":"x"},{"k":2,"v":"y"}]""", await JsonAsync(quoted, "[Order ]]Id] k, [a'b] v"));
        }

        [Fact]
        public async Task A_request_that_does_not_fit_the_table_is_a_bad_request()
        {
            using var env = await NewEnvAsync();
            var table = await NewTableAsync("CREATE TABLE @T (id int PRIMARY KEY, v int, total AS id * 2); INSERT INTO @T (id, v) VALUES (1, 1), (2, 2);");

            foreach (var (expected, change) in new (string, object)[]
            {
                ("the key has 2 values, the table's key has 1", Update(["1", "2"], Cell("v", "9"))),
                ("the key has 0 values", Delete()),
                ("a key is only for updates and deletes", new { kind = "Insert", key = new[] { "1" }, cells = new[] { Cell("v", "9") } }),
                ("an update or delete needs the row's key", new { kind = "Update", key = (string[]?)null, cells = new[] { Cell("v", "9") } }),
                ("the column \"V\" does not exist", Update(["1"], Cell("V", "9", "1"))),
                ("the column \"total\" can't be changed (the database computes it)", Update(["1"], Cell("total", "9", "2"))),
                ("the column \"v\" appears twice", Update(["1"], Cell("v", "9", "1"), Cell("v", "8", "1"))),
                ("an update must change at least one column", Update(["1"])),
                ("a delete has no column values", new { kind = "Delete", key = new[] { "1" }, cells = new[] { Cell("v", "9") } }),
                ("the loaded value of \"id\" isn't one this column can have", Delete("1 OR 1=1")),
            })
            {
                Assert.Contains("Change 2: " + expected, await env.RefuseAsync(table, Update(["2"], Cell("v", "9", "2")), change));
            }
        }
    }
}
