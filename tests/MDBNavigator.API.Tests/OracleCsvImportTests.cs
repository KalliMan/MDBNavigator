using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.Providers.Oracle;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Importing a file into Oracle; mirrors MySqlCsvImportTests. Written once, run against Oracle Free and XE. Each test makes its own schema and drops it. Every
    // import, through the API or directly in the provider, compares the whole schema before and after it from a connection of its own: nothing but the target table
    // may ever differ, and after an answer that says "not imported" not even that. The new table, the transaction, Stop and a lost connection are OracleTableFill's,
    // which OracleTableCopyTests tests with a copy; here is only what an import does itself.
    public abstract class OracleCsvImportTests : IAsyncLifetime
    {
        private readonly OracleServerFixture _fixture;
        private OracleTestSchema _schema = null!;
        private ApiSession _session = null!;
        private string _connectionId = "";

        protected OracleCsvImportTests(OracleServerFixture fixture) => _fixture = fixture;

        private bool Has23 => this is OracleCsvImportTestsOnFree;

        public async Task InitializeAsync()
        {
            _schema = await OracleTestSchema.CreateAsync(_fixture);
            await _schema.ExecAsync("CREATE TABLE neighbour (id NUMBER PRIMARY KEY)", "INSERT INTO neighbour VALUES (1)");
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _connectionId = await _fixture.ConnectAsync(_session, _fixture.ConnectBody(_schema.User, OracleTestSchema.Password));
        }

        public async Task DisposeAsync()
        {
            _session.Dispose();
            await _schema.DisposeAsync();
        }

        // ---- Helpers ----

        // A new table's columns: "ID:Integer".
        private static object[] New(params string[] columns) => [.. columns.Select((column, i) => new { source = i, name = column[..column.LastIndexOf(':')], type = column[(column.LastIndexOf(':') + 1)..] })];
        private static object[] Existing(params string[] columns) => [.. columns.Select((column, i) => new { source = i, name = column })];

        private MultipartFormDataContent Upload(string mode, string table, object[] columns, string csv, bool emptyAsNull, string? schema) => new()
        {
            { new StringContent(JsonSerializer.Serialize(new { database = _schema.User, schema = schema ?? _schema.User, table, mode, delimiter = "Comma", hasHeader = false, emptyAsNull, columns, sampleIsWholeFile = true }), Encoding.UTF8, "application/json"), "options" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "data.csv" }
        };

        private sealed record Answer(HttpStatusCode Status, bool Imported, long Rows, string? Error, long? Line, bool IsUnknown)
        {
            public long Completed => Imported && Error is null && !IsUnknown ? Rows : throw Unexpected();
            public string Refusal => !Imported && Rows == 0 && !IsUnknown && Error is not null ? Error : throw Unexpected();
            public string Kept => !Imported && Rows == 0 && IsUnknown && Error is not null ? Error : throw Unexpected();
            // Not ToString, which reads the three above.
            private Xunit.Sdk.XunitException Unexpected() => new($"Not the expected kind of answer: {Status}, imported {Imported}, {Rows} rows, unknown {IsUnknown}, line {Line}: {Error}");
        }

        private async Task<Answer> ImportAsync(string mode, string table, object[] columns, string csv, bool emptyAsNull = true, string? schema = null, bool mayChange = false)
        {
            var (before, others) = (await _schema.StateAsync(), await _schema.StateAsync(table));
            var response = await _session.Client.PostAsync($"/api/csvImport/import/{_connectionId}", Upload(mode, table, columns, csv, emptyAsNull, schema));
            var body = await response.JsonAsync();
            var answer = response.StatusCode == HttpStatusCode.OK
                ? new Answer(response.StatusCode, body.GetProperty("imported").GetBoolean(), body.GetProperty("rowsImported").GetInt64(), body.GetProperty("error").GetString(),
                    body.GetProperty("line").ValueKind == JsonValueKind.Null ? null : body.GetProperty("line").GetInt64(), body.GetProperty("outcomeUnknown").GetBoolean())
                : new Answer(response.StatusCode, false, 0, body.GetProperty("message").GetString(), null, false);
            if (!mayChange)
            {
                Assert.Equal(others, await _schema.StateAsync(table));
                if (!answer.Imported)
                {
                    Assert.Equal(before, await _schema.StateAsync());
                }
            }
            return answer;
        }

        private async Task<string> ScriptAsync(string mode, string table, object[] columns, string csv, HttpStatusCode status = HttpStatusCode.OK)
        {
            var before = await _schema.StateAsync();
            var response = await _session.Client.PostAsync($"/api/csvImport/script/{_connectionId}", Upload(mode, table, columns, csv, true, null)).ShouldBeAsync(status);
            Assert.Equal(before, await _schema.StateAsync());
            return status == HttpStatusCode.OK ? (await response.JsonAsync()).GetProperty("script").GetString()! : await response.ErrorMessageAsync();
        }

        private static string Csv(params string?[][] rows) => string.Concat(rows.Select(row => string.Join(",", row.Select(value => value is null ? "" : $"\"{value.Replace("\"", "\"\"")}\"")) + "\n"));

        // The script, run as it is in a session with other settings, gives the same table as the import.
        private async Task AssertScriptDoesTheSameAsync(string mode, string table, object[] columns, string csv, string? create = null)
        {
            Assert.True((await ImportAsync(mode, table, columns, csv)).Completed >= 0);
            var (definition, stored) = (await _schema.ColumnsAsync(table), await _schema.DumpAsync(table));
            Assert.NotEmpty(stored);
            await _schema.ExecAsync([$"DROP TABLE \"{table}\" PURGE", .. create is null ? [] : new[] { create }]);
            await _schema.RunScriptAsync(await ScriptAsync(mode, table, columns, csv));
            Assert.Equal(definition, await _schema.ColumnsAsync(table));
            Assert.Equal(stored, await _schema.DumpAsync(table));
        }

        // ---- A new table ----

        [Fact]
        public async Task A_new_table_holds_every_value_of_the_file()
        {
            var csv = Csv(
                ["it's \"x\", ünï 漢 😀 & q'[a]' ", "1", "9007199254740993", "0.1", "yes", "2026-02-28", "2026-02-28T23:59:59.123456", "2026-06-15 10:00:00+02:00", "6F9619FF-8b86-d011-b42d-00c04fc964ff"],
                ["line\r\nline\n;\n/\n--", "-5", "-9223372036854775808", "12345678901234567890.0123456789", "f", "0001-01-01", "9999-12-31 9:05", "2026-06-15", "6f9619ff-8b86-d011-b42d-00c04fc964ff"],
                [new string('ü', 40_000), " 7 ", "0", "1e-10", "1", "9999-12-31", "2026-02-28", "2026-10-25T02:30:00.5-0330", null],
                [null, null, null, null, null, null, null, null, null]);
            var columns = New("Text Column:Text", "I:Integer", "B:BigInt", "N:Numeric", "Yes?:Boolean", "D:Date", "TS:Timestamp", "TZ:TimestampTz", "U:Uuid");

            await AssertScriptDoesTheSameAsync("Create", "New Sales", columns, csv);

            Assert.Equal(["Text Column|CLOB", "I|NUMBER(10,0)", "B|NUMBER(19,0)", "N|NUMBER", Has23 ? "Yes?|BOOLEAN" : "Yes?|NUMBER(1,0)", "D|DATE", "TS|TIMESTAMP(6)", "TZ|TIMESTAMP(6) WITH TIME ZONE", "U|VARCHAR2(36)"],
                await _schema.LinesAsync("""
                    SELECT column_name, data_type || CASE WHEN data_precision IS NOT NULL THEN '(' || data_precision || ',' || data_scale || ')' WHEN data_type = 'VARCHAR2' THEN '(' || char_length || ')' END
                    FROM user_tab_columns WHERE table_name = 'New Sales' AND nullable = 'Y' ORDER BY column_id
                    """));
            Assert.Equal(["1|9007199254740993|.1|2026-02-28 00:00:00|2026-02-28 23:59:59.123456|2026-06-15 10:00:00.000000 +02:00|6F9619FF-8b86-d011-b42d-00c04fc964ff",
                    "-5|-9223372036854775808|12345678901234567890.0123456789|0001-01-01 00:00:00|9999-12-31 09:05:00.000000|2026-06-15 00:00:00.000000 +00:00|6f9619ff-8b86-d011-b42d-00c04fc964ff",
                    "7|0|.0000000001|9999-12-31 00:00:00|2026-02-28 00:00:00.000000|2026-10-25 02:30:00.500000 -03:30|", "||||||"],
                (await _schema.LinesAsync("""
                    SELECT i, TO_CHAR(b), TO_CHAR(n), TO_CHAR(d, 'YYYY-MM-DD HH24:MI:SS'), TO_CHAR(ts, 'YYYY-MM-DD HH24:MI:SS.FF6'), TO_CHAR(tz, 'YYYY-MM-DD HH24:MI:SS.FF6 TZR'), u FROM "New Sales"
                    """)).OrderBy(line => line[0] is '1' ? 0 : line[0] is '-' ? 1 : line[0] is '7' ? 2 : 3));
        }

        [Theory]
        [InlineData("Integer", "12345678901", "it has more digits than NUMBER(10) keeps")]
        [InlineData("Integer", "1.5", "NUMBER(10) keeps no decimal places")]
        [InlineData("Integer", "007", "a number doesn't keep the 0 or the + at the beginning")]
        [InlineData("Numeric", "1,234", "a number is written in digits")]
        [InlineData("Boolean", "maybe", "it takes true or false, yes or no, on or off, 1 or 0")]
        [InlineData("Date", "2026-02-30", "the calendar has no such date or time")]
        [InlineData("Timestamp", "2026-02-28 10:00:00+01:00", "TIMESTAMP(6) has no time zone, so the offset would be lost")]
        [InlineData("Timestamp", "2026-02-28 10:00:00.1234567", "")]
        [InlineData("TimestampTz", "2026-02-28 10:00:00 Europe/Berlin", "it has a region's name, and an import takes only offsets, such as +01:00")]
        [InlineData("Uuid", "x", "a uuid is written like 6f9619ff-8b86-d011-b42d-00c04fc964ff")]
        public async Task A_later_row_that_does_not_fit_names_its_place_and_leaves_nothing(string type, string value, string problem)
        {
            // Behind the first statement's rows.
            var csv = string.Concat(Enumerable.Repeat("1,\n", 2500)) + Csv(["2", value]);

            var answer = await ImportAsync("Create", "S", New("ID:Integer", $"V:{type}"), csv);

            Assert.Contains(problem, answer.Refusal);
            Assert.Contains($"\"{value}\"", answer.Refusal);
            Assert.Equal(2501, answer.Line);
        }

        // With and without the box: to Oracle an empty text is NULL.
        [Fact]
        public async Task An_empty_value_is_NULL_whatever_was_chosen()
        {
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER, v VARCHAR2(10), c CLOB)");
            foreach (var emptyAsNull in new[] { true, false })
            {
                Assert.Equal(1, (await ImportAsync("Append", "T", Existing("ID", "V", "C"), "1,,\n", emptyAsNull)).Completed);
            }
            Assert.Equal(["2"], await _schema.LinesAsync("SELECT COUNT(*) FROM t WHERE v IS NULL AND c IS NULL"));
        }

        [Fact]
        public async Task Names_are_taken_exactly_and_wrong_ones_change_nothing()
        {
            Assert.Equal(1, (await ImportAsync("Create", "My x", New("select:Integer", "Größe:Text"), "1,a\n")).Completed);
            Assert.Equal(["select", "Größe"], await _schema.LinesAsync("SELECT column_name FROM user_tab_columns WHERE table_name = 'My x' ORDER BY column_id"));
            Assert.Equal($"Something named NEIGHBOUR already exists in {_schema.User}. Choose another name, or add the rows to it if it is a table.", (await ImportAsync("Create", "NEIGHBOUR", New("ID:Integer"), "1\n")).Refusal);
            Assert.Contains("isn't one that Oracle can have", (await ImportAsync("Create", "T", New("a\"b:Integer"), "1\n")).Refusal);
            Assert.Contains(" is too long: Oracle takes 128 bytes", (await ImportAsync("Create", "T", New(new string('ü', 65) + ":Integer"), "1\n")).Refusal);
            Assert.Equal("For Oracle the schema is the database: the two must be the same.", (await ImportAsync("Create", "T", New("ID:Integer"), "1\n", schema: "OTHER")).Refusal);
            Assert.Contains("at most 1,000 columns", (await ImportAsync("Create", "T", New([.. Enumerable.Range(1, 1001).Select(i => $"C{i}:Integer")]), string.Join(',', Enumerable.Repeat("1", 1001)) + "\n")).Refusal);
        }

        // As wide as a table can be: a statement with 1,000 arrays.
        [Fact]
        public async Task A_file_as_wide_as_a_table_can_be()
        {
            var csv = string.Concat(Enumerable.Range(0, 50).Select(row => string.Join(',', Enumerable.Range(0, 1000).Select(column => $"{row}-{column}")) + "\n"));

            Assert.Equal(50, (await ImportAsync("Create", "WIDE", New([.. Enumerable.Range(0, 1000).Select(i => $"C{i}:Text")]), csv)).Completed);
        }

        // ---- An existing table ----

        [Fact]
        public async Task Every_type_of_an_existing_table_gets_exactly_the_files_value()
        {
            var create = $"""
                CREATE TABLE t (id NUMBER, n2 NUMBER(10,2), n1 NUMBER(1), f FLOAT, bf BINARY_FLOAT, bd BINARY_DOUBLE, ch CHAR(5), v VARCHAR2(4000), nv NVARCHAR2(20), c CLOB, cn NCLOB, r RAW(10), da DATE, t3 TIMESTAMP(3),
                  tz TIMESTAMP(9) WITH TIME ZONE, tl TIMESTAMP WITH LOCAL TIME ZONE, ds INTERVAL DAY TO SECOND, ym INTERVAL YEAR TO MONTH, j JSON{(Has23 ? ", b BOOLEAN" : "")})
                """;
            await _schema.ExecAsync(create);
            string[] columns = ["ID", "N2", "N1", "F", "BF", "BD", "CH", "V", "NV", "C", "CN", "R", "DA", "T3", "TZ", "TL", "DS", "YM", "J", .. Has23 ? ["B"] : Array.Empty<string>()];
            string?[] first = ["007", "1.20", "true", "0.1", "0.1", "-1.5e300", "a", new string('ü', 2000), "漢😀", new string('漢', 40_000), "n\n", "00ff", "2026-02-28 1:02", "2026-02-28T10:00:00.1200", "2026-02-28 10:00:00.123456789Z",
                "2026-02-28 10:00:00+02:00", "5 01:02:03.5", "-3-4", "{\"a\": [1, 2.50, \"ü\"]}", "on"];

            await AssertScriptDoesTheSameAsync("Append", "T", Existing(columns), Csv([.. first.Take(columns.Length)], [.. Enumerable.Repeat((string?)null, columns.Length)]), create);

            Assert.Equal(["7|1.2|1|2026-02-28 01:02:00|120|2026-02-28 10:00:00.123456789 +00:00|08:00"], await _schema.LinesAsync("""
                SELECT id, n2, n1, TO_CHAR(da, 'YYYY-MM-DD HH24:MI:SS'), TO_CHAR(t3, 'FF3'), TO_CHAR(tz, 'YYYY-MM-DD HH24:MI:SS.FF9 TZR'), TO_CHAR(tl AT TIME ZONE 'UTC', 'HH24:MI') FROM t WHERE id IS NOT NULL
                """));
        }

        // The server gives the first large value to the JSON column (OracleWrite.Place). Both are JSON here, and nothing would refuse them.
        [Fact]
        public async Task Large_values_in_front_of_a_JSON_column_stay_in_their_columns()
        {
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER, c CLOB, j JSON)");
            var (text, json) = ($"{{\"c\":\"{new string('c', 40_000)}\"}}", $"{{\"j\":\"{new string('j', 40_000)}\"}}");

            Assert.Equal(1, (await ImportAsync("Append", "T", Existing("ID", "C", "J"), Csv(["1", text, json]))).Completed);

            Assert.Equal("1|{\"c\":\"c|40008|{\"j\":\"j|40008", await _schema.LineAsync("SELECT id, SUBSTR(c, 1, 7), LENGTH(c), SUBSTR(JSON_SERIALIZE(j RETURNING CLOB), 1, 7), LENGTH(JSON_SERIALIZE(j RETURNING CLOB)) FROM t"));
        }

        [Theory]
        [InlineData("V VARCHAR2(3)", "ü漢", "ORA-12899: ")]
        [InlineData("V NUMBER(4,2)", "123.5", "it has more digits than NUMBER(4,2) keeps")]
        [InlineData("V NUMBER(4,2)", "1.234", "NUMBER(4,2) keeps 2 decimal places, and the value has more")]
        [InlineData("V NUMBER NOT NULL", "", "the column takes no NULL, and the file has no value here")]
        [InlineData("V NUMBER CHECK (V < 5)", "7", "ORA-02290: ")]
        [InlineData("V NUMBER UNIQUE", "1", "ORA-00001: ")]
        [InlineData("V JSON", "{", "")]
        public async Task A_value_that_an_existing_column_would_change_or_refuse_names_its_place(string column, string value, string problem)
        {
            await _schema.ExecAsync($"CREATE TABLE t (id NUMBER, {column})");

            var answer = await ImportAsync("Append", "T", Existing("ID", "V"), $"1,{(column.Contains("JSON") ? "\"\"\"1\"\"\"" : "1")}\n2,{Csv([value.Length == 0 ? null : value])}");

            Assert.Contains(problem, answer.Refusal);
            Assert.Equal(2, answer.Line);
        }

        [Fact]
        public async Task What_the_file_does_not_have_is_the_tables_and_the_numbers_go_on()
        {
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, v VARCHAR2(10) DEFAULT 'x', w NUMBER, twice AS (w * 2))");

            Assert.Equal(2, (await ImportAsync("Append", "T", Existing("W", "ID"), "5,10\n6,8\n")).Completed);

            await _schema.ExecAsync("INSERT INTO t (w) VALUES (7)");
            Assert.Equal(["8|x|6|12", "10|x|5|10", "11|x|7|14"], await _schema.LinesAsync("SELECT id, v, w, twice FROM t ORDER BY id"));
        }

        [Fact]
        public async Task What_cannot_be_written_is_refused_and_changes_nothing()
        {
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER GENERATED ALWAYS AS IDENTITY, twice AS (1 + 1), b BLOB, x XMLTYPE)", "CREATE TABLE ro (id NUMBER)", "ALTER TABLE ro READ ONLY");
            foreach (var (column, problem) in new[] { ("ID", "is numbered by the database (GENERATED ALWAYS)"), ("TWICE", "is computed from others"), ("B", "has the type BLOB"), ("X", "has the type "), ("NONE", "has no column named NONE") })
            {
                Assert.Contains(problem, (await ImportAsync("Append", "T", Existing(column), "1\n")).Refusal);
                Assert.Contains(problem, await ScriptAsync("Append", "T", Existing(column), "1\n", HttpStatusCode.BadRequest));
            }
            Assert.Equal("RO is switched to read-only (ALTER TABLE ... READ ONLY), so no rows can be added to it.", (await ImportAsync("Append", "RO", Existing("ID"), "1\n")).Refusal);
            Assert.Equal(HttpStatusCode.NotFound, (await ImportAsync("Append", "MISSING", Existing("ID"), "1\n")).Status);
        }

        [Fact]
        public async Task What_a_trigger_saved_by_itself_is_said()
        {
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER PRIMARY KEY)", "CREATE TABLE seen (id NUMBER)",
                "CREATE TRIGGER audit_t BEFORE INSERT ON t FOR EACH ROW DECLARE PRAGMA AUTONOMOUS_TRANSACTION; BEGIN INSERT INTO seen VALUES (:NEW.id); COMMIT; END;");

            var answer = await ImportAsync("Append", "T", Existing("ID"), "1\n1\n", mayChange: true);

            Assert.Contains("ORA-00001: ", answer.Kept);
            Assert.EndsWith("No rows were added to T, but it has a trigger that saves in a transaction of its own (AUDIT_T), and what that wrote stays.", answer.Kept);
            Assert.Equal("0|2", await _schema.LineAsync("SELECT (SELECT COUNT(*) FROM t), (SELECT COUNT(*) FROM seen) FROM dual"));
        }

        [Fact]
        public async Task The_script_says_what_it_leaves_after_an_error()
            => Assert.Equal("""
                -- Import into "New": 2 rows.
                -- Oracle saves a CREATE TABLE at once, so after an error this script leaves the table, without rows.
                -- Import leaves nothing: it fills the table under a temporary name and renames it at the end.

                CREATE TABLE "New" (
                    ID NUMBER(10),
                    V CLOB
                );

                INSERT INTO "New" (ID, V)
                VALUES (1, TO_CLOB('it''s'));
                INSERT INTO "New" (ID, V)
                VALUES (2, NULL);

                COMMIT;
                """.ReplaceLineEndings("\n"), await ScriptAsync("Create", "New", New("ID:Integer", "V:Text"), "1,it's\n2,\n"));

        // ---- The provider directly ----

        private static async IAsyncEnumerable<string?[]> Rows(int count, Func<Task>? then = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var i = 1; i <= count; i++)
            {
                yield return [$"{i}"];
            }
            await (then?.Invoke() ?? Task.CompletedTask);
            ct.ThrowIfCancellationRequested();
        }

        private TableImportSpec Spec(TableImportMode mode) => new() { Schema = _schema.User, Table = "T", Mode = mode, Columns = [new ImportColumn("ID", mode == TableImportMode.Create ? ImportColumnType.Integer : null)] };

        // The column takes 40 digits, which the driver can't parse: the import must not have to.
        [Fact]
        public async Task A_number_of_40_digits_can_go_into_an_identity_column()
        {
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER GENERATED BY DEFAULT AS IDENTITY, w NUMBER)");
            var nines = new string('9', 40);

            var answer = await ImportAsync("Append", "T", Existing("ID", "W"), nines + ",1\n", mayChange: true);

            Assert.Equal("All 1 rows were imported. The next number of ID wasn't moved: a row has the last number that the column can give, or one beyond it. A later row can get a number that is taken, so give the column other numbers before you add rows.", answer.Kept);
            Assert.Equal([$"{nines}|1"], await _schema.LinesAsync("SELECT TO_CHAR(id), w FROM t"));
        }

        [Theory]
        [InlineData(TableImportMode.Create)]
        [InlineData(TableImportMode.Append)]
        public async Task Stop_leaves_nothing_behind(TableImportMode mode)
        {
            if (mode == TableImportMode.Append)
            {
                await _schema.ExecAsync("CREATE TABLE t (id NUMBER)");
            }
            var before = await _schema.StateAsync();
            await using var client = await _schema.ClientAsync();
            using var stop = new CancellationTokenSource();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TableImport.Import(Spec(mode), Rows(5000, stop.CancelAsync), stop.Token));

            Assert.Equal(before, await _schema.StateAsync());
            // The connection goes on, or is replaced.
            Assert.Equal(10, await client.TableImport.Import(Spec(mode), Rows(10)));
        }

        // The rows before the broken one are the server's to judge first.
        [Fact]
        public async Task Of_two_problems_the_first_in_the_file_is_named()
        {
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER(5) CHECK (id <> 3))");

            Assert.Equal(3, (await ImportAsync("Append", "T", Existing("ID"), "1\n2\n3\nx\n")).Line);
            Assert.Equal(3, (await ImportAsync("Append", "T", Existing("ID"), "1\n2\nx\n3\n")).Line);
        }

        // The rows are in, so it is no failure of the import, but the user must know.
        [Fact]
        public async Task A_next_number_that_cannot_be_moved_is_said()
        {
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER GENERATED BY DEFAULT AS IDENTITY)");
            await using var other = await OracleTestSchema.CreateAsync(_fixture, "CREATE SESSION");
            await _schema.ExecAsync($"GRANT INSERT ON t TO {other.User}");
            await using var client = await other.ClientAsync(schema: _schema.User);

            var kept = await Assert.ThrowsAsync<ChangesKeptException>(() => client.TableImport.Import(Spec(TableImportMode.Append), Rows(3)));

            Assert.StartsWith("All 3 rows were imported. The next number of ID may not be behind the new rows yet: the server refused to move it (ORA-01031: ", kept.Message);
            Assert.Equal("3", await _schema.LineAsync("SELECT COUNT(*) FROM t"));
        }

        [Fact]
        public async Task The_rights_an_import_needs()
        {
            await using var other = await OracleTestSchema.CreateAsync(_fixture, "CREATE SESSION");
            await using var client = await other.ClientAsync();
            var spec = new TableImportSpec { Schema = other.User, Table = "T", Mode = TableImportMode.Create, Columns = [new ImportColumn("ID", ImportColumnType.Integer)] };

            Assert.Equal($"An import into a new table in {other.User} needs the right CREATE TABLE, which this user doesn't have.",
                (await Assert.ThrowsAsync<InvalidScriptException>(() => client.TableImport.Import(spec, Rows(1)))).Message);
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleCsvImportTestsOnFree : OracleCsvImportTests
    {
        public OracleCsvImportTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleCsvImportTestsOnXe : OracleCsvImportTests
    {
        public OracleCsvImportTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
