using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.Providers.MySql;
using MySqlConnector;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using static MDBNavigator.API.Tests.Infrastructure.MySqlCopyServer;

namespace MDBNavigator.API.Tests
{
    // Importing a CSV file into MySQL and MariaDB. Written once, run against both. Each test makes its own database and drops it. Every
    // import, through the API or directly in the provider, compares the whole database before and after it from a connection of its own:
    // nothing but the target table may ever differ, and after an answer that says "not imported" not even that.
    // What happens to a connection, a trigger or a COMMIT is mostly MySqlTableFill's, which MySqlTableCopyTests tests with a copy.
    public abstract class MySqlCsvImportTests : IAsyncLifetime
    {
        private const string Zone = "Europe/Berlin";
        private const string Longtext = ". Choose longtext for the column to keep its values as they are.";

        private readonly MySqlServerFixture _fixture;
        private readonly MySqlCopyServer _server;
        private readonly string _database = $"csv_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private string _connectionId = "";

        protected MySqlCsvImportTests(MySqlServerFixture fixture)
        {
            _fixture = fixture;
            _server = new MySqlCopyServer(fixture.Host, fixture.Port, fixture.IsMariaDb);
        }

        public async Task InitializeAsync()
        {
            // A character set that has few characters: a new table must not get it.
            await _server.ExecAsync("", $"CREATE DATABASE {_database} CHARACTER SET latin1 COLLATE latin1_bin; CREATE TABLE {_database}.neighbour (id int PRIMARY KEY, v varchar(10)); INSERT {_database}.neighbour VALUES (1, 'a'), (2, NULL)");
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _connectionId = await _fixture.ConnectAsync(_session);
        }

        public async Task DisposeAsync()
        {
            _session.Dispose();
            await _server.ExecAsync("", $"DROP DATABASE {_database}");
        }

        // ---- Helpers ----

        private Task ExecAsync(string sql) => _server.ExecAsync(_database, sql);
        private Task<string> TextAsync(string sql) => _server.TextAsync(_database, sql);
        private Task<List<string>> RowsAsync(string sql) => _server.RowsAsync(_database, sql);
        private Place To(string table) => new(_server, _database, table);

        // A new table's columns: "id:Integer".
        private static object[] New(params string[] columns) => [.. columns.Select((column, i) => new { source = i, name = column[..column.LastIndexOf(':')], type = column[(column.LastIndexOf(':') + 1)..] })];
        private static object[] Existing(params string[] columns) => [.. columns.Select((column, i) => new { source = i, name = column })];

        private MultipartFormDataContent Upload(string mode, string table, object[] columns, string csv, bool emptyAsNull, bool hasHeader, string? schema) => new()
        {
            { new StringContent(JsonSerializer.Serialize(new { database = _database, schema = schema ?? _database, table, mode, delimiter = "Comma", hasHeader, emptyAsNull, columns, sampleIsWholeFile = true }), Encoding.UTF8, "application/json"), "options" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "data.csv" }
        };

        private sealed record Answer(HttpStatusCode Status, bool Imported, long Rows, string? Error, long? Line, bool IsUnknown)
        {
            public long Completed => Imported && Error is null && !IsUnknown ? Rows : throw Unexpected();
            public string Refusal => !Imported && Rows == 0 && !IsUnknown && Error is not null ? Error : throw Unexpected();
            public string Kept => !Imported && Rows == 0 && IsUnknown && Error is not null ? Error : throw Unexpected();
            // Not ToString, which reads the three above.
            public string Text => $"{Status}, imported {Imported}, {Rows} rows, unknown {IsUnknown}, line {Line}: {Error}";
            private Xunit.Sdk.XunitException Unexpected() => new($"Not the expected kind of answer: {Text}");
        }

        private async Task<Answer> ImportAsync(string mode, string table, object[] columns, string csv, bool emptyAsNull = true, bool hasHeader = false, string? schema = null, string? mayChange = null, string? connectionId = null)
        {
            var before = await _server.StateAsync(_database);
            var others = await _server.StateAsync(_database, table);
            var response = await _session.Client.PostAsync($"/api/csvImport/import/{connectionId ?? _connectionId}", Upload(mode, table, columns, csv, emptyAsNull, hasHeader, schema));
            var body = await response.JsonAsync();
            var answer = response.StatusCode == HttpStatusCode.OK
                ? new Answer(response.StatusCode, body.GetProperty("imported").GetBoolean(), body.GetProperty("rowsImported").GetInt64(), body.GetProperty("error").GetString(),
                    body.GetProperty("line").ValueKind == JsonValueKind.Null ? null : body.GetProperty("line").GetInt64(), body.GetProperty("outcomeUnknown").GetBoolean())
                : new Answer(response.StatusCode, false, 0, body.GetProperty("message").GetString(), null, false);
            if (mayChange is null)
            {
                Assert.Equal(others, await _server.StateAsync(_database, table));
                if (!answer.Imported)
                {
                    Assert.Equal(before, await _server.StateAsync(_database));
                }
            }
            return answer;
        }

        private async Task<string> ScriptAsync(string mode, string table, object[] columns, string csv, bool emptyAsNull = true, HttpStatusCode status = HttpStatusCode.OK, string? connectionId = null)
        {
            var before = await _server.StateAsync(_database);
            var response = await _session.Client.PostAsync($"/api/csvImport/script/{connectionId ?? _connectionId}", Upload(mode, table, columns, csv, emptyAsNull, false, null)).ShouldBeAsync(status);
            Assert.Equal(before, await _server.StateAsync(_database));
            return status == HttpStatusCode.OK ? (await response.JsonAsync()).GetProperty("script").GetString()! : await response.ErrorMessageAsync();
        }

        private static string Csv(params string?[][] rows) => string.Concat(rows.Select(row => string.Join(",", row.Select(value => value is null ? "" : $"\"{value.Replace("\"", "\"\"")}\"")) + "\n"));

        // Every value as text, in the order of the first column; in UTC.
        private async Task<List<string>> StoredAsync(string table)
        {
            var columns = await RowsAsync($"SELECT CONCAT(DATA_TYPE, '|', COLUMN_NAME) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = '{_database}' AND TABLE_NAME = {MySqlSqlLiteral.For(table)} ORDER BY ORDINAL_POSITION");
            return await RowsAsync($"SELECT {string.Join(", ", columns.Select(column => column.Split('|', 2)).Select(column => column[0] switch
            {
                "float" or "double" => $"CAST({Quote(column[1])} AS DOUBLE)",
                "bit" => $"CAST({Quote(column[1])} AS UNSIGNED)",
                "binary" or "varbinary" or "blob" => $"CONCAT('0x', HEX({Quote(column[1])}))",
                _ => $"CAST({Quote(column[1])} AS CHAR)"
            }))} FROM {Quote(table)} ORDER BY 1");
        }

        // Without the server's collation, which differs.
        private async Task<string> TypesAsync(string table) => string.Join("; ", await RowsAsync(
            $"SELECT CONCAT(COLUMN_NAME, ' ', COLUMN_TYPE, ' ', IS_NULLABLE, ' ', COALESCE(CHARACTER_SET_NAME, '-')) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = '{_database}' AND TABLE_NAME = {MySqlSqlLiteral.For(table)} ORDER BY ORDINAL_POSITION"));

        // The script, run as it is in a session in another zone and mode, gives the same table as the import.
        private async Task AssertScriptDoesTheSameAsync(string mode, string table, object[] columns, string csv, string? setup = null, bool emptyAsNull = true)
        {
            Assert.True((await ImportAsync(mode, table, columns, csv, emptyAsNull)).Completed >= 0);
            var (definition, stored) = (await _server.DefinitionAsync(_database, table), await StoredAsync(table));
            await ExecAsync($"DROP TABLE {Quote(table)}; {setup}");
            var script = await ScriptAsync(mode, table, columns, csv, emptyAsNull);
            // As an editor on Windows saves it.
            await _server.RunScriptAsync(_database, "SET SESSION time_zone = '-03:00', sql_mode = 'ANSI_QUOTES,NO_BACKSLASH_ESCAPES';\n" + script.Replace("\n", "\r\n"));
            Assert.Equal(definition, await _server.DefinitionAsync(_database, table));
            Assert.Equal(stored, await StoredAsync(table));
        }

        // The provider directly.
        private static async IAsyncEnumerable<string?[]> Stream(IEnumerable<string?[]> rows, Func<Task>? then = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (var row in rows)
            {
                yield return row;
            }
            await (then?.Invoke() ?? Task.CompletedTask);
            ct.ThrowIfCancellationRequested();
        }

        private static IEnumerable<string?[]> Numbers(int count) => Enumerable.Range(1, count).Select(i => new string?[] { $"{i}" });
        private static ImportColumn[] Id(TableImportMode mode) => [new ImportColumn("id", mode == TableImportMode.Create ? ImportColumnType.Integer : null)];

        // ---- A new table ----

        [Fact]
        public async Task A_new_table_holds_every_value_of_the_file()
        {
            await using var zone = await _server.WithGlobalAsync("time_zone", Zone);
            string[] columns = ["n:Integer", "big:BigInt", "dec:Numeric", "ok:Boolean", "day:Date", "at:Timestamp", "tz:TimestampTz", "id:Uuid", "t:Text", "j:Jsonb"];
            var odd = "жук 🐞 'q' \"d\"\r\na\nb\\\nc\u0001\u001a%_";
            var csv = Csv(
                ["1", "9223372036854775807", "1234567890123456789012345678.0123456789", "yes", "2024-01-02", "2024-01-02 03:04:05.123456", "2024-02-01T03:04:05.123456+05:30", "6f9619ff-8b86-d011-b42d-00c04fc964ff", " 007 ", "{\"a\":  1.50}"],
                ["2", "-9223372036854775808", "-0.0000000001", "F", "1000-01-01", "0001-01-01", "2026-10-25 02:30:00", "00000000-0000-0000-0000-000000000000", odd, "[]"],
                ["3", " 5 ", "1.5E-7", "0", "9999-12-31", "9999-12-31T23:59:59.999999", "2026-10-25 02:30:00+02", "6F9619FF-8B86-D011-B42D-00C04FC964FF", "1,5  ", "\"ü\\u0041\""],
                ["4", null, null, null, null, null, null, null, null, null]);

            await AssertScriptDoesTheSameAsync("Create", "new table", New(columns), csv);

            Assert.Equal([
                $"1|9223372036854775807|1234567890123456789012345678.0123456789|1|2024-01-02|2024-01-02 03:04:05.123456|2024-01-31 21:34:05.123456|6f9619ff-8b86-d011-b42d-00c04fc964ff| 007 |{(_server.IsMariaDb ? "{\"a\":  1.50}" : "{\"a\": 1.5}")}",
                $"2|-9223372036854775808|-0.0000000001|0|1000-01-01|0001-01-01 00:00:00.000000|2026-10-25 02:30:00.000000|00000000-0000-0000-0000-000000000000|{odd}|[]",
                $"3|5|0.0000001500|0|9999-12-31|9999-12-31 23:59:59.999999|2026-10-25 00:30:00.000000|6F9619FF-8B86-D011-B42D-00C04FC964FF|1,5  |{(_server.IsMariaDb ? "\"ü\\u0041\"" : "\"üA\"")}",
                "4|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>"
            ], await StoredAsync("new table"));
            Assert.Equal($"n int{Digits(11)} YES -; big bigint{Digits(20)} YES -; dec decimal(38,10) YES -; ok tinyint(1) YES -; day date YES -; at datetime(6) YES -; tz datetime(6) YES -; id char(36) YES utf8mb4; t longtext YES utf8mb4; "
                + (_server.IsMariaDb ? "j longtext YES utf8mb4" : "j json YES -"), await TypesAsync("new table"));
            string Digits(int count) => _server.IsMariaDb ? $"({count})" : "";
        }

        [Fact]
        public async Task A_new_decimal_column_grows_with_its_values()
        {
            // The rows before are stored by then: 1.5 MB is more than one statement has.
            var pad = new string('x', 300);
            var csv = string.Concat(Enumerable.Range(1, 5000).Select(i => $"{i},1.5,{pad}\n")) + "5001,0.12345678901234567891,x\n" + $"5002,-{new string('9', 40)},x\n";
            Assert.Equal(5002, (await ImportAsync("Create", "d", New("id:Integer", "d:Numeric", "t:Text"), csv)).Completed);
            Assert.Contains("; d decimal(60,20) YES -;", await TypesAsync("d"));
            Assert.Equal(["1.50000000000000000000|5000", "0.12345678901234567891|1", $"-{new string('9', 40)}.00000000000000000000|1"], await RowsAsync("SELECT CAST(d AS CHAR), COUNT(*) FROM d GROUP BY d ORDER BY COUNT(*) DESC, d DESC"));

            await AssertScriptDoesTheSameAsync("Create", "e", New("d:Numeric"), $"{new string('9', 60)}\n1.25\n");
            var answer = await ImportAsync("Create", "f", New("d:Numeric"), $"{new string('9', 60)}\n0.000001\n");
            Assert.Equal("Line 2, column d: with this value the column needs more digits than a decimal can have (65, of them 30 after the point)" + Longtext + " The value is \"0.000001\".", answer.Refusal);
        }

        [Theory]
        [InlineData("Integer", "2147483648", "Out of range value for column 'v'")]
        [InlineData("Integer", "1.5", "a whole number is written in digits, with a minus sign in front when it is negative" + Longtext)]
        [InlineData("Integer", "007", "a number doesn't keep the 0 or the + at the beginning" + Longtext)]
        [InlineData("Numeric", "1,5", "a number is written in digits with a point, without thousands separators or an exponent" + Longtext)]
        [InlineData("Boolean", "maybe", "boolean takes true or false, yes or no, on or off, 1 or 0" + Longtext)]
        [InlineData("Date", "01/02/2024", "a date is written 2026-01-22" + Longtext)]
        [InlineData("Date", "2024-02-30", "Incorrect date value: '2024-02-30' for column")]
        [InlineData("Timestamp", "2024-01-02 03:04:05+01:00", "datetime has no time zone, so the offset would be lost" + Longtext)]
        [InlineData("Timestamp", "2024-01-02 24:00:00", "Incorrect datetime value: '2024-01-02 24:00:00' for column")]
        [InlineData("Uuid", "6f9619ff8b86d011b42d00c04fc964ff", "a uuid is written like 6f9619ff-8b86-d011-b42d-00c04fc964ff" + Longtext)]
        [InlineData("Jsonb", "{a:1}", "it isn't valid JSON" + Longtext)]
        public async Task A_later_row_that_does_not_fit_names_its_place_and_leaves_nothing(string type, string value, string problem)
        {
            // Line 1 is the header, the first row has two lines; a batch of rows has been sent by then.
            var pad = new string('x', 400);
            var csv = "id,v,t\n1,,\"a\nb\"\n" + string.Concat(Enumerable.Repeat($"2,,{pad}\n", 6000)) + $"3,\"{value}\",x\n4,,x\n";
            var answer = await ImportAsync("Create", "later", New("id:Integer", $"v:{type}", "t:Text"), csv, hasHeader: true);

            Assert.StartsWith("Line 6004, column v: ", answer.Refusal);
            Assert.Contains(problem, answer.Refusal);
            Assert.DoesNotContain("_mdbnavigator_", answer.Refusal);
            Assert.Equal(6004, answer.Line);
        }

        [Fact]
        public async Task An_empty_value_is_NULL_or_an_empty_text_as_chosen()
        {
            await AssertScriptDoesTheSameAsync("Create", "empty", New("id:Integer", "t:Text"), "1,\n2,\" \"\n", emptyAsNull: false);
            Assert.Equal(["1|0", "2|1"], await RowsAsync("SELECT id, CHAR_LENGTH(t) FROM `empty` ORDER BY id"));
            Assert.StartsWith("Line 2, column id: a whole number is written in digits", (await ImportAsync("Create", "empty2", New("id:Integer", "t:Text"), "1,\n,x\n", emptyAsNull: false)).Refusal);
        }

        [Fact]
        public async Task Names_are_taken_exactly_and_wrong_ones_change_nothing()
        {
            await AssertScriptDoesTheSameAsync("Create", "o'dd `na\"me\\ ü漢", New("sel`ect:Integer", "a.b'c\\:Text"), "1,x\n");
            await ExecAsync("CREATE VIEW taken AS SELECT 1 AS a");
            Assert.StartsWith("Something named taken already exists in ", (await ImportAsync("Create", "taken", New("a:Integer"), "1\n")).Refusal);
            Assert.StartsWith("Something named taken already exists in ", await ScriptAsync("Create", "taken", New("a:Integer"), "1\n", status: HttpStatusCode.BadRequest));
            Assert.Contains("has a character that MySQL and MariaDB don't allow in names", (await ImportAsync("Create", "a🐞", New("a:Integer"), "1\n")).Refusal);
            Assert.Contains("Incorrect column name", (await ImportAsync("Create", "t", New("a :Integer"), "1\n")).Refusal);
            Assert.Contains("Duplicate column name", (await ImportAsync("Create", "t", New("a:Integer", "A:Integer"), "1,2\n")).Refusal);
            Assert.Equal("For MySQL and MariaDB the schema is the database: the two must be the same.", (await ImportAsync("Create", "t", New("a:Integer"), "1\n", schema: "smoke")).Refusal);
        }

        [Fact]
        public async Task A_file_as_wide_as_a_table_can_be()
        {
            const int width = 1017;
            var row = string.Join(",", Enumerable.Range(1, width)) + "\n";
            Assert.Equal(2, (await ImportAsync("Create", "wide", New([.. Enumerable.Range(1, width).Select(i => $"c{i}:Integer")]), row + row)).Completed);
            Assert.Equal("1|1017", (await RowsAsync("SELECT c1, c1017 FROM wide"))[1]);
            // InnoDB keeps a part of every text in the row: the table can't be made, and that is said before the first row.
            Assert.Contains("Row size too large", (await ImportAsync("Create", "texts", New([.. Enumerable.Range(1, width).Select(i => $"c{i}:Text")]), row)).Refusal);
            Assert.Equal("A table can have at most 1,017 columns in MySQL and MariaDB, and 1,018 were chosen.",
                (await ImportAsync("Create", "wider", New([.. Enumerable.Range(1, width + 1).Select(i => $"c{i}:Integer")]), string.Join(",", Enumerable.Range(1, width + 1)) + "\n")).Refusal);
        }

        // ---- An existing table ----

        [Fact]
        public async Task Every_type_of_an_existing_table_gets_exactly_the_files_value()
        {
            await using var zone = await _server.WithGlobalAsync("time_zone", Zone);
            const string setup = """
                CREATE TABLE t (id int PRIMARY KEY, ti tinyint, tu tinyint unsigned, bo tinyint(1), bu bigint unsigned, zf int(5) unsigned zerofill, de decimal(65,30), fl float, db double, b1 bit(1), b64 bit(64), ch char(10) CHARACTER SET utf8mb4,
                  l1 varchar(50) CHARACTER SET latin1, sj text CHARACTER SET sjis, u16 varchar(20) CHARACTER SET utf16, tx text CHARACTER SET utf8mb4, bn binary(3), vb varbinary(9), bl blob,
                  en enum('','a','b''c','ü') CHARACTER SET utf8mb4, st set('x','y','z z'), da date, dt datetime, d3 datetime(3), ts timestamp NULL, t6 timestamp(6) NULL, ti0 time, t3 time(3), yr year, js json) CHARACTER SET latin1;
                """;
            await ExecAsync(setup);
            string[] names = ["id", "TI", "tu", "bo", "bu", "zf", "de", "fl", "db", "b1", "b64", "ch", "l1", "sj", "u16", "tx", "bn", "vb", "bl", "en", "st", "da", "dt", "d3", "ts", "t6", "ti0", "t3", "yr", "js"];
            var csv = Csv(
                ["1", "-128", "255", "true", "18446744073709551615", "42", "-12345678901234567890123456789012345.123456789012345678901234567891", "0.1", "1.7976931348623157e308", "on", "18446744073709551615", "a b", "äöüß€", "漢カ\\", "漢😀", "it's \\ \n\u001a ",
                    "0x010203", "0x", "0x5C27", "b'c", "z z,x", "2026-02-28", "2026-12-31T23:59", "2026-01-02 03:04:05.678", "2026-10-25 02:30:00+02:00", "2026-10-25T01:30:00.123456Z", "-838:59:59", "9:11", "1901", "{\"b\": [1, 2.5]}"],
                ["2", "007", "+5", "7", "0", "0", "1.5e-7", "-3.4028235e38", "0.30000000000000004", "0", "0", "", "", "", "", "", "0x000000", "0x00", "0x", "", "", "1000-01-01T00:00:00.000", "1000-01-01", "9999-12-31 23:59:59.999", "2026-10-25 02:30:00", "1970-01-01 00:00:01", "00:00:00", "838:59:59", "0", "null"]);

            await AssertScriptDoesTheSameAsync("Append", "t", Existing(names), csv, setup, emptyAsNull: false);

            Assert.Equal([
                "1|-128|255|1|18446744073709551615|00042|-12345678901234567890123456789012345.123456789012345678901234567891|0.10000000149011612|1.7976931348623157E+308|1|18446744073709551615|a b|äöüß€|漢カ\\|漢😀|it's \\ \n\u001a |0x010203|0x|0x5C27|b'c|x,z z|2026-02-28|"
                    + "2026-12-31 23:59:00|2026-01-02 03:04:05.678|2026-10-25 00:30:00|2026-10-25 01:30:00.123456|-838:59:59|09:11:00.000|1901|{\"b\": [1, 2.5]}",
                "2|7|5|7|0|00000|0.000000150000000000000000000000|-3.4028234663852886E+38|0.30000000000000004|0|0||||||0x000000|0x00|0x|||1000-01-01|1000-01-01 00:00:00|9999-12-31 23:59:59.999|2026-10-25 02:30:00|1970-01-01 00:00:01.000000|00:00:00|838:59:59.000|0000|null"
            ], await StoredAsync("t"));
            Assert.Equal(1, (await ImportAsync("Append", "t", Existing(names), "3" + new string(',', 29) + "\n")).Completed);
            Assert.Equal("3" + string.Concat(Enumerable.Repeat("|<null>", 29)), (await StoredAsync("t"))[2]);
        }

        // What the servers would store as another value, with a note or without a word, and what they refuse themselves. The bad value
        // is in a later statement than the first rows.
        [Theory]
        [InlineData("tinyint", "128", "Out of range value for column 'v'")]
        [InlineData("tinyint unsigned", "-1", "Out of range value for column 'v'")]
        [InlineData("int", "12.5", "a whole number is written in digits, with a minus sign in front when it is negative.")]
        [InlineData("int", "1e3", "a whole number is written in digits, with a minus sign in front when it is negative.")]
        [InlineData("int", "1 000", "a whole number is written in digits, with a minus sign in front when it is negative.")]
        [InlineData("decimal(5,2)", "1.005", "decimal keeps 2 decimal places, and the value has more.")]
        [InlineData("decimal(5,2)", "1000", "Out of range value for column 'v'")]
        [InlineData("float", "0.123456789", "float keeps about 7 significant digits, and the value has more.")]
        [InlineData("float unsigned", "-1", "Out of range value for column 'v'")]
        [InlineData("float(5,2)", "12345", "Out of range value for column 'v'")]
        [InlineData("bit(3)", "8", "Data too long for column 'v'|Out of range value for column 'v'")]
        [InlineData("year", "26", "a year is written with four digits, or 0.")]
        [InlineData("year", "1900", "Out of range value for column 'v'")]
        [InlineData("varchar(3)", "abcd", "Data too long for column 'v'")]
        [InlineData("varchar(3)", "abc ", "varchar would cut the white space at its end, because the value is too long.")]
        [InlineData("char(3)", "ab ", "char keeps no blanks at the end of a value.")]
        [InlineData("varbinary(2)", "0x010203", "Data too long for column 'v'")]
        [InlineData("varbinary(2)", "ab", "binary data is written 0x and two hex digits for each byte.")]
        [InlineData("binary(2)", "0x01", "binary(2) takes exactly 2 bytes, and the value has 1.")]
        [InlineData("varchar(9) CHARACTER SET latin1", "漢", "the column's character set, latin1, doesn't have one of its characters, or takes it for another one.")]
        [InlineData("varchar(9) CHARACTER SET utf8mb3", "🐞", "the column's character set, utf8mb3, doesn't have one of its characters, or takes it for another one.")]
        [InlineData("enum('a','b')", "2", "it isn't one of the column's values, written exactly as they are defined.")]
        [InlineData("enum('a','b')", "A", "it isn't one of the column's values, written exactly as they are defined.")]
        [InlineData("set('a','b')", "a,c", "it has a value the column doesn't take: each must be one of the column's values, written exactly as defined, with commas between them.")]
        [InlineData("date", "2026-01-01 10:00:00", "a date is written 2026-01-22.")]
        [InlineData("date", "2026-02-29", "Incorrect date value: '2026-02-29' for column")]
        [InlineData("datetime", "2026-01-01 10:00:00.5", "datetime keeps whole seconds, and the value has a fraction of a second.")]
        [InlineData("datetime", "2026-02-30 10:00:00", "Incorrect datetime value: '2026-02-30 10:00:00' for column")]
        [InlineData("timestamp", "1969-12-31 10:00:00", "Incorrect datetime value: '1969-12-31 10:00:00' for column")]
        [InlineData("time", "839:00:00", "Incorrect time value: '839:00:00' for column|Out of range value for column 'v'")]
        [InlineData("time", "10:61:00", "Incorrect time value: '10:61:00' for column")]
        [InlineData("json", "[1", "it isn't valid JSON.")]
        [InlineData("int NOT NULL", "", "the column takes no NULL, and the file has no value here.")]
        [InlineData("timestamp NOT NULL", "", "the column takes no NULL, and the file has no value here.")]
        public async Task A_value_that_an_existing_column_would_change_or_refuse_names_its_place(string type, string value, string problems)
        {
            await ExecAsync($"CREATE TABLE t (id int PRIMARY KEY, v {type}, pad text)");
            var pad = new string('x', 400);
            var ok = type.Contains("NOT NULL") ? type.StartsWith("int", StringComparison.Ordinal) ? "1" : "2026-01-01" : "";
            var csv = string.Concat(Enumerable.Range(1, 3000).Select(i => $"{i},{ok},{pad}\n")) + $"3001,{(value == "" ? "" : $"\"{value.Replace("\"", "\"\"")}\"")},x\n3002,{ok},x\n";

            var answer = await ImportAsync("Append", "t", Existing("id", "v", "pad"), csv);

            Assert.StartsWith("Line 3001, column v: ", answer.Refusal);
            Assert.True(problems.Split('|').Any(answer.Refusal.Contains), answer.Refusal);
            Assert.Equal(3001, answer.Line);
        }

        // In strict mode or not, and with or without zero dates: a value arrives as it is, or not at all.
        [Theory]
        [InlineData("")]
        [InlineData("STRICT_TRANS_TABLES,NO_ZERO_DATE,NO_ZERO_IN_DATE")]
        [InlineData("ALLOW_INVALID_DATES")]
        public async Task Dates_that_the_calendar_does_not_have_arrive_exactly_or_not_at_all(string mode)
        {
            await using var setting = await _server.WithGlobalAsync("sql_mode", mode);
            await ExecAsync("CREATE TABLE t (d date, dt datetime, ts timestamp NULL)");
            foreach (var (value, taken) in new[] { ("0000-00-00", mode != "STRICT_TRANS_TABLES,NO_ZERO_DATE,NO_ZERO_IN_DATE"), ("2026-00-15", mode != "STRICT_TRANS_TABLES,NO_ZERO_DATE,NO_ZERO_IN_DATE"), ("2026-02-31", mode == "ALLOW_INVALID_DATES") })
            {
                foreach (var column in new[] { "d", "dt" })
                {
                    // A connection of its own: one of the pool keeps the mode it began with.
                    MySqlConnection.ClearAllPools();
                    await ExecAsync("DELETE FROM t");
                    var answer = await ImportAsync("Append", "t", Existing(column), value + "\n");
                    Assert.True(answer.Imported == taken, $"{mode} {column} {value}: {answer.Text}");
                    Assert.Equal(taken ? [value + (column == "dt" ? " 00:00:00" : "")] : [], await RowsAsync($"SELECT CAST({column} AS CHAR) FROM t"));
                }
            }
        }

        [Fact]
        public async Task Every_character_arrives_as_it_is_or_is_refused()
        {
            var characters = Enumerable.Range(1, 0xFFFD).Where(code => code is < 0xD800 or > 0xDFFF).Select(code => char.ConvertFromUtf32(code)).Append("🐞").ToList();
            foreach (var set in new[] { "latin1", "sjis", "cp932", "eucjpms", "gbk", "big5", "utf8mb3", "utf16", "greek" })
            {
                await ExecAsync($"CREATE TABLE s_{set} (id int PRIMARY KEY, v varchar(4) CHARACTER SET {set})");
                var columns = new[] { new ImportColumn("id", null), new ImportColumn("v", null) };
                // One import for each, so only a sample of those after ASCII.
                var random = new Random(set.Length);
                var (stored, refused) = (new List<string>(), 0);
                foreach (var character in characters.Take(127).Concat(Enumerable.Range(0, 60).Select(_ => characters[random.Next(characters.Count)])).Distinct())
                {
                    var (rows, error) = await _server.ImportAsync(To($"s_{set}"), TableImportMode.Append, columns, Stream([[$"{char.ConvertToUtf32(character, 0)}", character + "x"]]), compares: false);
                    if (rows == 1)
                    {
                        stored.Add($"{char.ConvertToUtf32(character, 0)}|{Convert.ToHexString(Encoding.UTF8.GetBytes(character + "x"))}");
                    }
                    else
                    {
                        refused++;
                        Assert.Equal($"the column's character set, {set}, doesn't have one of its characters, or takes it for another one.", Assert.IsType<TableImportFailedException>(error).Message);
                    }
                }
                Assert.Equal(stored.Order(StringComparer.Ordinal), (await RowsAsync($"SELECT id, HEX(CONVERT(v USING utf8mb4)) FROM s_{set}")).Order(StringComparer.Ordinal));
                Assert.True(stored.Count >= 120, $"{set}: {stored.Count} stored, {refused} refused");
            }
        }

        // MySQL reads a number that isn't a whole one as a double, and not always as the nearest.
        [Fact]
        public async Task Numbers_in_json_arrive_as_they_are_or_are_refused()
        {
            if (_server.IsMariaDb)
            {
                return;
            }
            await ExecAsync("CREATE TABLE t (id int, v json)");
            var random = new Random(210);
            var (stored, refused) = (0, 0);
            for (var i = 0; i < 400; i++)
            {
                double number;
                do { number = BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue)); } while (!double.IsNormal(number));
                var (rows, error) = await _server.ImportAsync(To("t"), TableImportMode.Append, [new("id", null), new("v", null)], Stream([[$"{i}", $"[{number.ToString("R", CultureInfo.InvariantCulture)}]"]]), compares: false);
                if (rows == 0)
                {
                    refused++;
                    Assert.Equal("MySQL's json would keep another number than one of these.", Assert.IsType<TableImportFailedException>(error).Message);
                    continue;
                }
                stored++;
                Assert.Equal(number, double.Parse((await TextAsync($"SELECT CAST(v AS CHAR) FROM t WHERE id = {i}")).Trim('[', ']'), CultureInfo.InvariantCulture));
            }
            Assert.True(stored > 100 && refused > 0, $"{stored} stored, {refused} refused");
        }

        // The numbers (12.50) are asked about, in fewer statements than rows, and in as many as max_allowed_packet needs.
        [Fact]
        public async Task Json_that_the_server_is_asked_about_may_be_long()
        {
            if (_server.IsMariaDb)
            {
                return;
            }
            await using var packet = await _server.WithGlobalAsync("max_allowed_packet", "1048576");
            MySqlConnection.ClearAllPools();
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, v json)");
            string Long(int id, char c, int length) => $"{id},\"[\"\"{new string(c, length)}\"\",12.50]\"\n";
            // Both servers' quotes are doubled in the statement: 300 rows of 18,000 bytes there.
            var csv = string.Concat(Enumerable.Range(1, 300).Select(i => Long(i, '\'', 9000))) + Long(301, 'x', 900_000) + "302,\"[1.50]\"\n";
            Assert.Equal(302, (await ImportAsync("Append", "t", Existing("id", "v"), csv)).Completed);
            Assert.Equal("300|1|1", (await RowsAsync("SELECT SUM(CHAR_LENGTH(v->>'$[0]') = 9000), SUM(CHAR_LENGTH(v->>'$[0]') = 900000), SUM(v = CAST('[1.5]' AS JSON)) FROM t")).Single());
            // Its text as MySQL gives it, with blanks, is longer than the packet.
            var dense = $"303,\"[{string.Concat(Enumerable.Repeat("1,", 450_000))}12.50]\"\n";
            Assert.StartsWith("Line 1, column v: it is too long for the server to check whether it would be kept as it is (max_allowed_packet). The value is ", (await ImportAsync("Append", "t", Existing("id", "v"), dense)).Refusal);
        }

        // Read back by the server as numbers and as the text itself.
        [Fact]
        public async Task Values_at_random_come_back_as_they_were()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, d double, f float, n decimal(30,10), x mediumtext CHARACTER SET utf8mb4, b varbinary(200), t datetime(6))");
            var random = new Random(2010);
            const string alphabet = "a'\"\\%_\u0001\n\r\t ,;`ü漢🐞\u001a\u00a0--/*#";
            var runes = alphabet.EnumerateRunes().Select(rune => rune.ToString()).ToArray();
            var rows = Enumerable.Range(0, 3000).Select(id =>
            {
                double d;
                float f;
                do { d = BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue)); } while (!double.IsNormal(d));
                do { f = BitConverter.Int32BitsToSingle(random.Next(int.MinValue, int.MaxValue)); } while (!float.IsNormal(f));
                var bytes = new byte[random.Next(200)];
                random.NextBytes(bytes);
                return new string?[] { $"{id}", d.ToString("R", CultureInfo.InvariantCulture), f.ToString("R", CultureInfo.InvariantCulture), $"{random.NextInt64()}.{random.Next(1_000_000_000):D9}0",
                    string.Concat(Enumerable.Range(0, random.Next(id % 500 == 0 ? 60_000 : 30)).Select(_ => runes[random.Next(runes.Length)])), "0x" + Convert.ToHexString(bytes),
                    new DateTime(random.NextInt64(DateTime.MaxValue.Ticks / 10) * 10).ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture) };
            }).ToList();

            Assert.Equal(3000, (await ImportAsync("Append", "t", Existing("id", "d", "f", "n", "x", "b", "t"), Csv([.. rows]), emptyAsNull: false)).Completed);

            var stored = await RowsAsync("SELECT id, d, CAST(f AS DOUBLE), CAST(n AS CHAR), HEX(x), CONCAT('0x', HEX(b)), CAST(t AS CHAR) FROM t ORDER BY id");
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var expected = string.Create(CultureInfo.InvariantCulture, $"{row[0]}|{double.Parse(row[1]!, CultureInfo.InvariantCulture)}|{(double)float.Parse(row[2]!, CultureInfo.InvariantCulture)}|{row[3]}|{Convert.ToHexString(Encoding.UTF8.GetBytes(row[4]!))}|{row[5]}|{row[6]}");
                Assert.True(expected == stored[i], $"Row {i}: {expected[..Math.Min(300, expected.Length)]} is stored as {stored[i][..Math.Min(300, stored[i].Length)]}");
            }
        }

        [Fact]
        public async Task What_the_file_does_not_have_is_the_tables_and_numbers_are_kept()
        {
            await using var zone = await _server.WithGlobalAsync("time_zone", Zone);
            await ExecAsync("CREATE TABLE t (id int AUTO_INCREMENT PRIMARY KEY, a int, g int GENERATED ALWAYS AS (a * 2) VIRTUAL, r decimal(5,1) GENERATED ALWAYS AS (a / 3) STORED, made datetime DEFAULT CURRENT_TIMESTAMP, d varchar(9) DEFAULT 'x', ts timestamp NULL) AUTO_INCREMENT = 5");
            Assert.Equal(2, (await ImportAsync("Append", "t", Existing("id", "a"), "0,1\n7,2\n")).Completed);
            Assert.Equal(1, (await ImportAsync("Append", "t", Existing("a", "ts"), "3,2026-06-01 10:00\n")).Completed);
            Assert.Equal(["0|1|2|0.3|x|<null>", "7|2|4|0.7|x|<null>", "8|3|6|1.0|x|2026-06-01 10:00:00"], await RowsAsync("SELECT id, a, g, r, d, CAST(ts AS CHAR) FROM t ORDER BY id"));
            // The local time of the server, although the rows with timestamps are written in UTC.
            Assert.Equal("0", await TextAsync($"SELECT COUNT(*) FROM t WHERE ABS(TIMESTAMPDIFF(SECOND, made, CONVERT_TZ(UTC_TIMESTAMP(), '+00:00', '{Zone}'))) > 60"));
        }

        [Fact]
        public async Task What_cannot_be_written_is_refused_and_changes_nothing()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, g int GENERATED ALWAYS AS (id) VIRTUAL, p point, n int NOT NULL, CONSTRAINT positive CHECK (id > 0)); INSERT INTO t (id, n) VALUES (1, 1); CREATE TABLE isam (id int) ENGINE = MyISAM; CREATE VIEW v AS SELECT id FROM t;"
                + " CREATE TABLE child (id int, CONSTRAINT parent FOREIGN KEY (id) REFERENCES t (id))");
            Assert.Equal("Column g is generated, so its values can't be imported.", (await ImportAsync("Append", "t", Existing("g"), "1\n")).Refusal);
            Assert.Equal("Column p has the type point, whose values can't be imported from a file.", (await ImportAsync("Append", "t", Existing("p"), "1\n")).Refusal);
            Assert.Equal("Table t has no column named x.", (await ImportAsync("Append", "t", Existing("x"), "1\n")).Refusal);
            Assert.Equal("The table isam uses the storage engine MyISAM, which can't undo an import that fails half-way. Import into a new table instead.", (await ImportAsync("Append", "isam", Existing("id"), "1\n")).Refusal);
            Assert.Equal($"Table none was not found in {_database}.", (await ImportAsync("Append", "none", Existing("id"), "1\n")).Refusal);
            Assert.StartsWith("Table v was not found in ", (await ImportAsync("Append", "v", Existing("id"), "1\n")).Refusal);
            Assert.Contains("doesn't have a default value", (await ImportAsync("Append", "t", Existing("id"), "2\n")).Refusal);

            var pad = string.Concat(Enumerable.Range(2, 3000).Select(i => $"{i},1\n"));
            Assert.Contains("Duplicate entry '1' for key", (await ImportAsync("Append", "t", Existing("id", "n"), pad + "1,1\n")).Refusal);
            Assert.Contains("positive", (await ImportAsync("Append", "t", Existing("id", "n"), pad + "-1,1\n")).Refusal);
            Assert.Contains("foreign key constraint fails", (await ImportAsync("Append", "child", Existing("id"), "1\n5\n")).Refusal);
            Assert.Equal("Line 3 has 3 values; the first line has 2.", (await ImportAsync("Append", "t", Existing("id", "n"), "2,1\n3,1\n4,1,1\n")).Refusal);
        }

        // ---- What stays ----

        [Fact]
        public async Task Triggers_run_and_what_they_wrote_is_not_forgotten()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, n int); CREATE TABLE isam (id int) ENGINE = MyISAM; CREATE TABLE small (n tinyint); CREATE TRIGGER tr AFTER INSERT ON t FOR EACH ROW INSERT INTO isam VALUES (NEW.id)");
            Assert.Equal(2, (await ImportAsync("Append", "t", Existing("id", "n"), "1,1\n2,2\n", mayChange: "isam")).Completed);

            var answer = await ImportAsync("Append", "t", Existing("id", "n"), "3,1\n2,1\n", mayChange: "isam");
            Assert.Contains("Duplicate entry '2' for key", answer.Kept);
            Assert.EndsWith(". No rows were added to t, but a trigger also wrote to a table that can't roll back, and what it wrote there stays.", answer.Kept);
            Assert.Equal("2", await TextAsync("SELECT COUNT(*) FROM t"));
            // Before a row was sent, no trigger ran.
            Assert.StartsWith("Line 1, column n: a whole number", (await ImportAsync("Append", "t", Existing("id", "n"), "3,x\n")).Refusal);

            // The file itself is wrong, after rows were sent.
            var pad = string.Concat(Enumerable.Range(10, 200_000).Select(i => $"{i},1\n"));
            answer = await ImportAsync("Append", "t", Existing("id", "n"), pad + "5\n", mayChange: "isam");
            Assert.Equal("Line 200001 has 1 values; the first line has 2. No rows were added to t, but a trigger also wrote to a table that can't roll back, and what it wrote there stays.", answer.Kept);
            Assert.Equal(200_001, answer.Line);

            // An error about another table's row.
            await ExecAsync("DROP TRIGGER tr; CREATE TRIGGER tr AFTER INSERT ON t FOR EACH ROW INSERT INTO small VALUES (NEW.n)");
            answer = await ImportAsync("Append", "t", Existing("id", "n"), "5,1\n6,1000\n");
            // The server says "at row 1": the trigger's own INSERT has one row. It is about line 2.
            Assert.Null(answer.Line);
            Assert.StartsWith("Error 1264 ", answer.Refusal);
            Assert.EndsWith("Out of range value for column 'n'. The table has triggers, or may have some that this user can't see, so the line isn't known: this can be about a row that one of them wrote.", answer.Refusal);
            // The trigger's own words name a row that wasn't sent.
            await ExecAsync("DROP TRIGGER tr; CREATE TRIGGER tr BEFORE INSERT ON t FOR EACH ROW BEGIN IF NEW.n = 0 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'not at row 99'; END IF; END");
            answer = await ImportAsync("Append", "t", Existing("id", "n"), "5,1\n6,0\n");
            Assert.Null(answer.Line);
            Assert.EndsWith("not at row 99", answer.Refusal);
            // Its statement writes several rows, and the server names the second of those: not the file's line 2.
            await ExecAsync("DROP TRIGGER tr; CREATE TRIGGER tr AFTER INSERT ON t FOR EACH ROW INSERT INTO small SELECT 1 UNION ALL SELECT NEW.n");
            answer = await ImportAsync("Append", "t", Existing("id", "n"), "5,1\n6,1\n7,1000\n");
            Assert.Null(answer.Line);
            Assert.StartsWith("Error 1264 ", answer.Refusal);
            Assert.DoesNotContain("at row", answer.Refusal);
        }

        // Rows wait for the server's answers together (MySqlTableImporter.ReadAsync), and the first problem is still the one that is named.
        [Theory]
        [InlineData("漢", 7, "x", 90, "Line 7, column v: the column's character set")]
        [InlineData("漢", 90, "x", 7, "Line 7, column n: a whole number")]
        [InlineData("漢", 7, "1,1", 9, "Line 7, column v: the column's character set")]
        [InlineData("漢", 9, "1,1", 7, "Line 7 has 4 values")]
        [InlineData("漢", 7, "x", 7, "Line 7, column v: the column's character set")]
        [InlineData("漢", 350, "x", 351, "Line 350, column v: the column's character set")]
        public async Task Of_rows_that_are_asked_about_together_the_first_problem_is_named(string text, int textLine, string number, int numberLine, string problem)
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, v varchar(9) CHARACTER SET latin1, n int)");
            // A new character in each row, so that each asks the server.
            var csv = string.Concat(Enumerable.Range(1, 400).Select(i => $"{i},{(i == textLine ? text : ((char)(0xC0 + i % 60)).ToString())},{(i == numberLine ? number : "1")}\n"));
            Assert.StartsWith(problem, (await ImportAsync("Append", "t", Existing("id", "v", "n"), csv)).Refusal);
            Assert.Equal("0", await TextAsync("SELECT COUNT(*) FROM t"));
        }

        // Nobody sees the rows being undone, so nobody knows what the trigger's table kept.
        [Fact]
        public async Task When_the_connection_is_lost_the_triggers_are_not_forgotten()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY); CREATE TABLE isam (id int) ENGINE = MyISAM; CREATE TRIGGER tr AFTER INSERT ON t FOR EACH ROW INSERT INTO isam VALUES (NEW.id)");
            var (_, error) = await _server.ImportAsync(To("t"), TableImportMode.Append, Id(TableImportMode.Append), Stream(Numbers(200_000), async () =>
            {
                foreach (var id in await _server.RowsAsync("", $"SELECT ID FROM information_schema.PROCESSLIST WHERE DB = '{_database}'"))
                {
                    await _server.ExecAsync("", $"KILL {id}");
                }
            }), compares: false);
            var failed = Assert.IsType<TableImportFailedException>(error);
            Assert.Equal("The connection to the server broke during the import.", failed.Message);
            Assert.Equal("No rows were added to t, but its triggers may have written to a table that can't undo changes.", failed.Kept);
            await WaitAsync(async () => await _server.TextAsync("", "SELECT COUNT(*) FROM information_schema.INNODB_TRX") == "0");
            Assert.Equal("0", await TextAsync("SELECT COUNT(*) FROM t"));
            Assert.NotEqual("0", await TextAsync("SELECT COUNT(*) FROM isam"));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_commit_without_an_answer_is_said(bool close)
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY)");
            using var proxy = new MySqlCommitProxy(_server.Host, _server.Port, close);
            var seconds = MySqlTableFill.CommitSeconds;
            MySqlTableFill.CommitSeconds = 2;
            try
            {
                var (_, error) = await _server.ImportAsync(To("t") with { Port = proxy.Port, IsPlain = true }, TableImportMode.Append, Id(TableImportMode.Append), Stream(Numbers(2)), compares: false);
                Assert.Equal($"The target server didn't confirm that it saved the import, so it isn't known whether it did. Look at t in {_database}: either all 2 rows were added, or none.", Assert.IsType<ChangesKeptException>(error).Message);
            }
            finally
            {
                MySqlTableFill.CommitSeconds = seconds;
            }
            Assert.Equal("2", await TextAsync("SELECT COUNT(*) FROM t"));
        }

        // At every piece of data the app sends, one after another: before the server has it (deliver: false), or after it has done it,
        // without its answer. What the import says must be true.
        [Theory]
        [InlineData(TableImportMode.Create, true, false)]
        [InlineData(TableImportMode.Create, false, true)]
        [InlineData(TableImportMode.Append, true, false)]
        [InlineData(TableImportMode.Append, false, true)]
        public async Task A_connection_that_breaks_at_any_moment(TableImportMode mode, bool deliver, bool staysBroken)
        {
            var (completed, unclear, failed) = (0, 0, 0);
            for (var piece = 1; ; piece++)
            {
                await ExecAsync("DROP TABLE IF EXISTS t" + (mode == TableImportMode.Append ? "; CREATE TABLE t (id int PRIMARY KEY)" : ""));
                using var proxy = new MySqlBreakingProxy(_server.Host, _server.Port, deliver, staysBroken);
                var (_, error) = await _server.ImportAsync(To("t") with { Port = proxy.Port, IsPlain = true }, mode, Id(mode), Stream(Numbers(10)), onConnected: () => proxy.Arm(piece), compares: false);

                await WaitAsync(async () => await _server.TextAsync("", "SELECT COUNT(*) FROM information_schema.INNODB_TRX") == "0");
                var tables = await RowsAsync("SHOW TABLES");
                var temporary = tables.SingleOrDefault(table => table.StartsWith("_mdbnavigator_", StringComparison.Ordinal));
                var count = tables.Contains("t") ? await TextAsync("SELECT COUNT(*) FROM t") : "0";
                if (error is null)
                {
                    completed++;
                    Assert.Equal("10", count);
                    Assert.Null(temporary);
                }
                else if (error is ChangesKeptException or TableImportFailedException { Kept: not null })
                {
                    unclear++;
                    Assert.True(count is "0" or "10");
                    if (temporary is not null)
                    {
                        Assert.Contains(temporary, (error as TableImportFailedException)?.Kept ?? error.Message);
                        await ExecAsync($"DROP TABLE `{temporary}`");
                    }
                }
                else
                {
                    failed++;
                    Assert.True(count == "0" && temporary is null, $"Something stayed at piece {piece}, and the import only said: {error}");
                    Assert.Equal("The connection to the server broke during the import.", Assert.IsType<TableImportFailedException>(error).Message);
                }
                if (!proxy.HasBroken)
                {
                    break;
                }
            }
            Assert.True(failed >= 5 && completed >= 1, $"{failed} failed, {completed} completed, {unclear} unclear");
        }

        // ---- While the file arrives ----

        [Theory]
        [InlineData(TableImportMode.Create)]
        [InlineData(TableImportMode.Append)]
        public async Task Stop_leaves_nothing_behind(TableImportMode mode)
        {
            await ExecAsync(mode == TableImportMode.Append ? "CREATE TABLE t (id int PRIMARY KEY)" : "DO 0");
            using var stop = new CancellationTokenSource();
            // Enough rows that some are sent before the stop.
            var (_, error) = await _server.ImportAsync(To("t"), mode, Id(mode), Stream(Numbers(300_000), stop.CancelAsync, stop.Token), stop.Token);
            Assert.IsAssignableFrom<OperationCanceledException>(error);
        }

        [Fact]
        public async Task A_table_with_the_new_name_made_during_the_import_stays_as_it_is()
        {
            var (_, error) = await _server.ImportAsync(To("t"), TableImportMode.Create, Id(TableImportMode.Create), Stream(Numbers(3), () => ExecAsync("CREATE TABLE t (other int)")), compares: false);
            Assert.Equal($"Something named t was made in {_database} during the import. Choose another name.", Assert.IsType<TableImportFailedException>(error).Message);
            Assert.Equal(["neighbour", "t"], await RowsAsync("SHOW TABLES"));
            Assert.Equal("0", await TextAsync("SELECT COUNT(other) FROM t"));
        }

        private static async Task WaitAsync(Func<Task<bool>> isDone)
        {
            for (var i = 0; !await isDone(); i++)
            {
                Assert.True(i < 300, "It didn't happen in 30 seconds.");
                await Task.Delay(100);
            }
        }

        // ---- The server ----

        // What a server's settings do to the values, to the statements, or to what the app's own queries return.
        [Theory]
        [InlineData("sql_mode", "NO_BACKSLASH_ESCAPES,ANSI_QUOTES,PIPES_AS_CONCAT,PAD_CHAR_TO_FULL_LENGTH")]
        [InlineData("sql_mode", "")]
        [InlineData("sql_mode", "EMPTY_STRING_IS_NULL,TIME_ROUND_FRACTIONAL")]
        [InlineData("sql_mode", "ORACLE")]
        [InlineData("max_allowed_packet", "65536")]
        [InlineData("explicit_defaults_for_timestamp", "0")]
        [InlineData("sql_select_limit", "1")]
        [InlineData("sql_notes", "0")]
        [InlineData("max_error_count", "0")]
        [InlineData("innodb_strict_mode", "0")]
        public async Task The_servers_settings_change_nothing(string variable, string value)
        {
            if (!_server.IsMariaDb && value is "EMPTY_STRING_IS_NULL,TIME_ROUND_FRACTIONAL" or "ORACLE" || variable == "sql_notes" && !_server.IsMariaDb)
            {
                return;
            }
            const string setup = "CREATE TABLE e (id int PRIMARY KEY, v varchar(9) CHARACTER SET utf8mb4, n decimal(4,1), ts timestamp(3) NULL)";
            await ExecAsync(setup);
            var csv = string.Concat(Enumerable.Range(1, 300).Select(i => $"{i},\"a\\' \",1.5,2026-10-25 00:30:00.123\n")) + "0,,,\n";
            await using var setting = await _server.WithGlobalAsync(variable, value);
            MySqlConnection.ClearAllPools();

            await AssertScriptDoesTheSameAsync("Create", "n", New("id:Integer", "v:Text", "n:Numeric", "ts:TimestampTz"), csv, emptyAsNull: true);
            await AssertScriptDoesTheSameAsync("Append", "e", Existing("id", "v", "n", "ts"), csv, setup);
            Assert.Equal(["300|a\\' |1.5|2026-10-25 00:30:00.123", "0|<null>|<null>|<null>"], await RowsAsync("SELECT id, v, CAST(n AS CHAR), CAST(ts AS CHAR) FROM e WHERE id IN (0, 300) ORDER BY id DESC"));
            Assert.Equal("301", await TextAsync("SELECT COUNT(*) FROM n"));
            // The script is as strict as the import, and a date stays a date.
            var strict = await ScriptAsync("Append", "e", Existing("id", "v"), "-1,1234567890\n");
            await Assert.ThrowsAsync<MySqlException>(() => _server.RunScriptAsync(_database, strict));
            await ExecAsync("CREATE TABLE numbered (id int AUTO_INCREMENT PRIMARY KEY, v varchar(9))");
            await _server.RunScriptAsync(_database, await ScriptAsync("Append", "numbered", Existing("id", "v"), "0,x\n"));
            Assert.Equal("0|x", (await RowsAsync("SELECT id, v FROM numbered")).Single());
            Assert.Equal(1, (await ImportAsync("Create", "dates", New("d:Date"), "2026-01-22\n")).Completed);
            Assert.Equal("d date YES -", await TypesAsync("dates"));
            Assert.Matches("^Line 1, column v: .*Data too long for column 'v'$", (await ImportAsync("Append", "e", Existing("id", "v"), "-1,1234567890\n")).Refusal);
        }

        [Fact]
        public async Task A_value_too_long_for_a_statement_names_its_line()
        {
            await using var packet = await _server.WithGlobalAsync("max_allowed_packet", "65536");
            MySqlConnection.ClearAllPools();
            var answer = await ImportAsync("Create", "t", New("t:Text"), "a\n" + new string('x', 100_000) + "\n");
            Assert.Equal("Line 2: the row is too long: the target server takes at most 65,536 bytes in one statement (max_allowed_packet).", answer.Refusal);
            Assert.Equal(1, (await ImportAsync("Create", "t", New("t:Text"), new string('ü', 20_000) + "\n")).Completed);
            Assert.Equal("20000", await TextAsync("SELECT CHAR_LENGTH(t) FROM t"));
        }

        // MariaDB ends a session whose transaction waits longer than these, as for a slow upload.
        [Fact]
        public async Task A_file_may_arrive_slowly()
        {
            if (!_server.IsMariaDb)
            {
                return;
            }
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY)");
            await using var any = await _server.WithGlobalAsync("idle_transaction_timeout", "1");
            await using var reading = await _server.WithGlobalAsync("idle_readonly_transaction_timeout", "1");
            await using var writing = await _server.WithGlobalAsync("idle_write_transaction_timeout", "1");
            MySqlConnection.ClearAllPools();
            async IAsyncEnumerable<string?[]> Slow()
            {
                // Before anything is written, and after some of it is.
                await Task.Delay(2500);
                foreach (var row in Numbers(200_000))
                {
                    yield return row;
                }
                await Task.Delay(2500);
                yield return ["0"];
            }
            Assert.Equal((200_001L, null), await _server.ImportAsync(To("t"), TableImportMode.Append, Id(TableImportMode.Append), Slow()));
        }

        // Who may only read gets the script, and an import that says what is missing.
        [Fact]
        public async Task The_rights_an_import_needs()
        {
            var user = $"csv_{Guid.NewGuid():N}"[..16];
            await ExecAsync($"CREATE TABLE t (id int); CREATE USER '{user}'@'%' IDENTIFIED BY 'Import-csv-1'; GRANT SELECT ON {_database}.* TO '{user}'@'%'");
            try
            {
                var reader = await _fixture.ConnectAsync(_session, _fixture.ConnectBody(user, "Import-csv-1", _database));
                Assert.Contains("CREATE TABLE `n`", await ScriptAsync("Create", "n", New("id:Integer"), "1\n", connectionId: reader));
                Assert.Contains("INSERT INTO `t`", await ScriptAsync("Append", "t", Existing("id"), "1\n", connectionId: reader));
                Assert.StartsWith("An import into a new table needs the privileges CREATE, INSERT, ALTER and DROP on the target database.", (await ImportAsync("Create", "n", New("id:Integer"), "1\n", connectionId: reader)).Refusal);
                Assert.Contains("INSERT command denied", (await ImportAsync("Append", "t", Existing("id"), "1\n", connectionId: reader)).Refusal);
            }
            finally
            {
                await _server.ExecAsync("", $"DROP USER '{user}'@'%'");
            }
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlCsvImportTestsOnMySql : MySqlCsvImportTests
    {
        public MySqlCsvImportTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlCsvImportTestsOnMariaDb : MySqlCsvImportTests
    {
        public MySqlCsvImportTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
