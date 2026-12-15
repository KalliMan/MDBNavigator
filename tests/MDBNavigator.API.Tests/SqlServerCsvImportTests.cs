using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Importing a CSV file into SQL Server, through the API. Each test makes its own database and drops it. Every import goes
    // through ImportAsync below, which compares the whole database before and after it from a connection of its own: nothing
    // but the target table may ever differ, and after an answer that says "not imported" not even that.
    // The app's login has French as its language, where 01/02 is the first of February and 1,5 is one and a half.
    [Collection(SqlServerCollection.Name)]
    public sealed class SqlServerCsvImportTests : IAsyncLifetime
    {
        private const string Password = "Import-french-1";

        private readonly SqlServerAppFixture _fixture;
        private readonly string _database = $"csv_{Guid.NewGuid():N}";
        private readonly string _login;
        private ApiSession _session = null!;
        private string _connectionId = "";

        public SqlServerCsvImportTests(SqlServerAppFixture fixture)
        {
            _fixture = fixture;
            _login = $"{_database}_fr";
        }

        public async Task InitializeAsync()
        {
            // SqlServerClient sets SqlClient up for this process, which has to happen before its first SqlConnection.
            RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);
            // Case-sensitive, and with another collation than the server's and tempdb's.
            await RunAsync("master", $"CREATE DATABASE {_database} COLLATE Polish_CS_AS;\nGO\nALTER DATABASE {_database} SET RECOVERY SIMPLE;\nGO\n"
                + $"CREATE LOGIN {_login} WITH PASSWORD = '{Password}', DEFAULT_LANGUAGE = French;");
            await RunAsync(_database, $"CREATE USER {_login} FOR LOGIN {_login}; ALTER ROLE db_owner ADD MEMBER {_login};\nGO\n"
                + "CREATE TABLE dbo.neighbour (id int IDENTITY PRIMARY KEY, v nvarchar(10)); INSERT dbo.neighbour VALUES (N'a'), (NULL);");
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _connectionId = await ConnectAsync(_fixture.Port);
        }

        public async Task DisposeAsync()
        {
            _session.Dispose();
            SqlConnection.ClearAllPools();
            await RunAsync("master", $"ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {_database}; DROP LOGIN {_login};");
        }

        // ---- Helpers ----

        private Task<string> ConnectAsync(int port, string? login = null) => _fixture.ConnectAsync(_session, new
        {
            serverType = "MS SQL Server", serverName = _fixture.Host, port, userName = login ?? _login, password = Password, databaseName = _database
        });

        private SqlConnection Connection(string database, string language = "us_english") => new(new SqlConnectionStringBuilder
        {
            DataSource = $"tcp:{_fixture.Host},{_fixture.Port}", UserID = SqlServerAppFixture.SaUser, Password = SqlServerAppFixture.SaPassword,
            InitialCatalog = database, TrustServerCertificate = true, ApplicationName = "MDBNavigator tests", CurrentLanguage = language
        }.ConnectionString);

        private async Task RunAsync(string database, string sql, string language = "us_english")
        {
            await using var connection = Connection(database, language);
            await connection.OpenAsync();
            foreach (var batch in sql.Replace("\r\n", "\n").Split("\nGO\n"))
            {
                await using var command = new SqlCommand(batch, connection) { CommandTimeout = 300 };
                await command.ExecuteNonQueryAsync();
            }
        }

        private Task RunAsync(string sql) => RunAsync(_database, sql);

        private async Task<List<string?[]>> RowsAsync(string sql)
        {
            await using var connection = Connection(_database);
            await connection.OpenAsync();
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 300 };
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string?[]>();
            while (await reader.ReadAsync())
            {
                rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))]);
            }
            return rows;
        }

        private async Task<string?> ScalarAsync(string sql) => (await RowsAsync(sql)).Single()[0];

        private static string Literal(string text) => $"N'{text.Replace("'", "''")}'";
        private static string Quoted(string name) => $"[{name.Replace("]", "]]")}]";

        // A table's rows in the order of its first column, every value as the exact text SQL Server itself writes for it. A text
        // has its length in bytes behind it, as blanks at the end and an empty text are easily overlooked.
        private async Task<List<string?[]>> StoredAsync(string table)
        {
            var columns = await RowsAsync($"SELECT QUOTENAME(name), TYPE_NAME(system_type_id) FROM sys.columns WHERE object_id = OBJECT_ID({Literal(table)}) ORDER BY column_id");
            Assert.NotEmpty(columns);
            return await RowsAsync($"SELECT {string.Join(", ", columns.Select(column => column[1] switch
            {
                "char" or "varchar" or "nchar" or "nvarchar" => $"CONVERT(nvarchar(max), {column[0]}) COLLATE Latin1_General_BIN2 + N'|' + CONVERT(nvarchar(20), DATALENGTH({column[0]}))",
                "text" or "ntext" => $"CONVERT(nvarchar(max), {column[0]})",
                "xml" => $"CONVERT(nvarchar(max), {column[0]}, 1)",
                // As .NET writes them: the shortest text that is this number and no other.
                "float" or "real" => column[0],
                "money" or "smallmoney" => $"CONVERT(varchar(50), {column[0]}, 2)",
                // No bytes at all give an empty text, not 0x.
                "binary" or "varbinary" or "timestamp" => $"CONVERT(varchar(max), {column[0]}, 1)",
                "image" => $"CONVERT(varchar(max), CONVERT(varbinary(max), {column[0]}), 1)",
                "int" or "bigint" or "smallint" or "tinyint" or "bit" or "decimal" or "numeric" or "uniqueidentifier" => $"CONVERT(varchar(50), {column[0]})",
                _ => $"CONVERT(varchar(50), {column[0]}, 121)"
            }))} FROM {table} ORDER BY {columns[0][0]}");
        }

        // As StoredAsync writes a text of a Unicode column.
        private static string Unicode(string text) => $"{text}|{text.Length * 2}";

        // The whole database: every table's rows and every object with its last change. Without the tables in except.
        private async Task<string> StateAsync(string[] except)
        {
            var text = new StringBuilder();
            var without = string.Join(", ", except.Select(table => $"ISNULL(OBJECT_ID({Literal(table)}), -1)").Append("-1"));
            foreach (var table in await RowsAsync($"SELECT QUOTENAME(s.name) + '.' + QUOTENAME(t.name) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE t.object_id NOT IN ({without}) ORDER BY t.object_id"))
            {
                // FOR JSON takes no CLR types.
                var columns = await RowsAsync($"SELECT QUOTENAME(c.name) FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID({Literal(table[0]!)}) AND t.is_assembly_type = 0");
                text.AppendLine(table[0]).AppendLine(await ScalarAsync($"SELECT (SELECT {string.Join(", ", columns.Select(column => column[0]))} FROM {table[0]} FOR JSON AUTO, INCLUDE_NULL_VALUES)"));
            }
            foreach (var row in await RowsAsync("SELECT o.name, CONVERT(varchar(30), o.modify_date, 126), CONVERT(varchar(50), i.last_value) FROM sys.objects o LEFT JOIN sys.identity_columns i ON i.object_id = o.object_id "
                + $"WHERE o.is_ms_shipped = 0 AND o.object_id NOT IN ({without}) AND o.parent_object_id NOT IN ({without}) ORDER BY o.object_id"))
            {
                text.AppendJoin('|', row).AppendLine();
            }
            return text.ToString();
        }

        private static object Column(int source, string name, string? type = null) => new { source, name, type };

        // A new table's columns: "id:Integer".
        private static object[] New(params string[] columns) => [.. columns.Select((column, i) => Column(i, column[..column.LastIndexOf(':')], column[(column.LastIndexOf(':') + 1)..]))];
        private static object[] Existing(params string[] columns) => [.. columns.Select((column, i) => Column(i, column))];

        private object Options(string mode, string table, object[] columns, bool emptyAsNull, bool hasHeader, string schema)
            => new { database = _database, schema, table, mode, delimiter = "Comma", hasHeader, emptyAsNull, columns, sampleIsWholeFile = true };

        private static MultipartFormDataContent Upload(object options, string csv) => new()
        {
            { new StringContent(JsonSerializer.Serialize(options), Encoding.UTF8, "application/json"), "options" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "data.csv" }
        };

        private sealed record Answer(HttpStatusCode Status, bool Imported, long Rows, string? Error, long? Line, bool IsUnknown)
        {
            public long Completed => Imported && Error is null && !IsUnknown ? Rows : throw new Xunit.Sdk.XunitException($"Not imported: {Status} {Error}");
            public string Refusal => !Imported && Rows == 0 && !IsUnknown && Error is not null ? Error : throw new Xunit.Sdk.XunitException($"Not refused: {this}");
        }

        // mayChange: tables that the target's triggers write to.
        private async Task<Answer> ImportAsync(string mode, string table, object[] columns, string csv, bool emptyAsNull = true, bool hasHeader = false,
            string schema = "dbo", string[]? mayChange = null, string? connectionId = null)
        {
            var name = $"{Quoted(schema)}.{Quoted(table)}";
            var before = await StateAsync([name, .. mayChange ?? []]);
            var everything = await StateAsync([]);

            var response = await _session.Client.PostAsync($"/api/csvImport/import/{connectionId ?? _connectionId}",
                Upload(Options(mode, table, columns, emptyAsNull, hasHeader, schema), csv));
            var body = await response.JsonAsync();
            var answer = response.StatusCode == HttpStatusCode.OK
                ? new Answer(response.StatusCode, body.GetProperty("imported").GetBoolean(), body.GetProperty("rowsImported").GetInt64(), body.GetProperty("error").GetString(),
                    body.GetProperty("line").ValueKind == JsonValueKind.Null ? null : body.GetProperty("line").GetInt64(), body.GetProperty("outcomeUnknown").GetBoolean())
                : new Answer(response.StatusCode, false, 0, body.GetProperty("message").GetString(), null, false);

            Assert.Equal(before, await StateAsync([name, .. mayChange ?? []]));
            if (!answer.Imported && !answer.IsUnknown && mayChange is null)
            {
                // But for the number an identity column is at, which no rollback takes back.
                Assert.Equal(WithoutIdentities(everything), WithoutIdentities(await StateAsync([])));
            }
            return answer;
        }

        private static string WithoutIdentities(string state) => string.Join("\n", state.Split('\n').Select(line => line.Count(c => c == '|') == 2 ? line[..line.LastIndexOf('|')] : line));

        private async Task<string> ScriptAsync(string mode, string table, object[] columns, string csv, bool emptyAsNull = true, bool hasHeader = false, string schema = "dbo")
        {
            var before = await StateAsync([]);
            var body = await (await _session.Client.PostAsync($"/api/csvImport/script/{_connectionId}", Upload(Options(mode, table, columns, emptyAsNull, hasHeader, schema), csv))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal(before, await StateAsync([]));
            return body.GetProperty("script").GetString()!;
        }

        private async Task<string> ScriptErrorAsync(string mode, string table, object[] columns, string csv, bool emptyAsNull = true)
            => await (await _session.Client.PostAsync($"/api/csvImport/script/{_connectionId}", Upload(Options(mode, table, columns, emptyAsNull, false, "dbo"), csv))
                .ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync();

        private static string Csv(IEnumerable<string?[]> rows)
            => string.Concat(rows.Select(row => string.Join(",", row.Select(value => value is null ? "" : $"\"{value.Replace("\"", "\"\"")}\"")) + "\n"));

        // Every row in its order: which value differs is easier to see than in two lists.
        private static void AssertRows(IReadOnlyList<string?[]> expected, IReadOnlyList<string?[]> actual)
        {
            Assert.Equal(expected.Count, actual.Count);
            for (var row = 0; row < expected.Count; row++)
            {
                Assert.Equal(expected[row].Length, actual[row].Length);
                for (var i = 0; i < expected[row].Length; i++)
                {
                    Assert.True(expected[row][i] == actual[row][i], $"Row {row + 1}, value {i + 1}: expected <{expected[row][i] ?? "NULL"}>, but <{actual[row][i] ?? "NULL"}> is stored.");
                }
            }
        }

        // The column list of a table, as the catalog has it.
        private async Task<string> DefinitionAsync(string table) => string.Join("; ", (await RowsAsync(
            $"SELECT name, TYPE_NAME(user_type_id), max_length, precision, scale, collation_name, is_nullable FROM sys.columns WHERE object_id = OBJECT_ID({Literal(table)}) ORDER BY column_id")).Select(row => string.Join(" ", row)));

        // The script, run by a user as it is, gives the same table as the import.
        private async Task AssertScriptDoesTheSameAsync(string mode, string table, object[] columns, string csv, string? setup = null, bool emptyAsNull = true)
        {
            Assert.True((await ImportAsync(mode, table, columns, csv, emptyAsNull)).Completed >= 0);
            var (definition, stored) = (await DefinitionAsync($"dbo.{Quoted(table)}"), await StoredAsync($"dbo.{Quoted(table)}"));

            await RunAsync($"DROP TABLE dbo.{Quoted(table)};");
            if (setup is not null)
            {
                await RunAsync(setup);
            }
            var script = await ScriptAsync(mode, table, columns, csv, emptyAsNull);
            // As an editor on Windows saves it.
            await RunAsync(_database, script.Replace("\n", "\r\n"), "Français");
            Assert.Equal(definition, await DefinitionAsync($"dbo.{Quoted(table)}"));
            AssertRows(stored, await StoredAsync($"dbo.{Quoted(table)}"));
        }

        // ---- A new table ----

        [Fact]
        public async Task A_new_table_holds_every_value_of_the_file()
        {
            string[] columns = ["n:Integer", "big:BigInt", "dec:Numeric", "ok:Boolean", "day:Date", "at:Timestamp", "tz:TimestampTz", "id:Uuid", "t:Text", "j:Jsonb"];
            var csv = Csv([
                ["1", "9223372036854775807", "1234567890123456789012345678.0123456789", "yes", "2024-01-02", "2024-01-02 03:04:05.1234567", "2024-02-01T03:04:05.1234567+05:30", "6f9619ff-8b86-d011-b42d-00c04fc964ff", " 007 ", "{\"a\":  1.50}"],
                ["-2147483648", "-9223372036854775808", "-0.0000000001", "F", "0001-01-01", "0001-01-01", "0001-01-01 00:00Z", "00000000-0000-0000-0000-000000000000", "жук 🐞 'q' \"d\"\r\na\nb\\\nc\u0001", "[]"],
                ["3", " 5 ", "1.5E-7", "0", "9999-12-31", "9999-12-31T23:59:59.9999999", "2024-06-01 12:00+02", "6F9619FF-8B86-D011-B42D-00C04FC964FF", "1,5", "x"],
                ["4", null, null, null, null, null, null, null, null, null]
            ]);

            Assert.Equal(4, (await ImportAsync("Create", "new table", New(columns), csv)).Completed);

            AssertRows([
                ["-2147483648", "-9223372036854775808", "-0.0000000001", "0", "0001-01-01", "0001-01-01 00:00:00.0000000", "0001-01-01 00:00:00.0000000 +00:00", "00000000-0000-0000-0000-000000000000", Unicode("жук 🐞 'q' \"d\"\r\na\nb\\\nc\u0001"), Unicode("[]")],
                ["1", "9223372036854775807", "1234567890123456789012345678.0123456789", "1", "2024-01-02", "2024-01-02 03:04:05.1234567", "2024-02-01 03:04:05.1234567 +05:30", "6F9619FF-8B86-D011-B42D-00C04FC964FF", Unicode(" 007 "), Unicode("{\"a\":  1.50}")],
                ["3", "5", "0.0000001500", "0", "9999-12-31", "9999-12-31 23:59:59.9999999", "2024-06-01 12:00:00.0000000 +02:00", "6F9619FF-8B86-D011-B42D-00C04FC964FF", Unicode("1,5"), Unicode("x")],
                ["4", null, null, null, null, null, null, null, null, null]
            ], await StoredAsync("dbo.[new table]"));
            Assert.Equal("n int 4 10 0  True; big bigint 8 19 0  True; dec decimal 17 38 10  True; ok bit 1 1 0  True; day date 3 10 0  True; at datetime2 8 27 7  True; "
                + "tz datetimeoffset 10 34 7  True; id uniqueidentifier 16 0 0  True; t nvarchar -1 0 0 Polish_CS_AS True; j nvarchar -1 0 0 Polish_CS_AS True", await DefinitionAsync("dbo.[new table]"));

            await RunAsync("DROP TABLE dbo.[new table];");
            await AssertScriptDoesTheSameAsync("Create", "new table", New(columns), csv);
        }

        [Fact]
        public async Task A_new_decimal_column_gets_the_places_its_values_need()
        {
            // More than the usual ten places, and in a later batch than the first rows.
            var csv = string.Concat(Enumerable.Repeat("1.5\n", 6000)) + "0.12345678901234567891\n";
            Assert.Equal(6001, (await ImportAsync("Create", "fraction", New("d:Numeric"), csv)).Completed);
            Assert.Equal("d decimal 17 38 20  True", await DefinitionAsync("dbo.fraction"));
            Assert.Equal("0.12345678901234567891", (await StoredAsync("dbo.fraction"))[0][0]);

            // Fewer places, as 38 digits are all there are.
            await AssertScriptDoesTheSameAsync("Create", "whole", New("d:Numeric"), "12345678901234567890123456789012345.5\n-1.125\n");
            Assert.Equal("d decimal 17 38 3  True", await DefinitionAsync("dbo.whole"));
            AssertRows([["-1.125"], ["12345678901234567890123456789012345.500"]], await StoredAsync("dbo.whole"));

            Assert.Equal("Line 2, column d: with this value the column needs more than the 38 digits a decimal can have. Choose nvarchar(max) for the column to keep its values as they are. The value is \"0.0001\".",
                (await ImportAsync("Create", "both", New("d:Numeric"), "12345678901234567890123456789012345.5\n0.0001\n")).Refusal);
        }

        [Theory]
        [InlineData("Integer", "2147483648", "int takes a whole number from -2147483648 to 2147483647")]
        [InlineData("Integer", "1.5", "int takes a whole number from -2147483648 to 2147483647")]
        [InlineData("Integer", "007", "a number doesn't keep the 0 or the + at the beginning")]
        [InlineData("Numeric", "1,5", "decimal(38,10) takes a number with a point for the decimals and nothing else in it, like 1234.5")]
        [InlineData("Boolean", "maybe", "bit takes true or false, yes or no, on or off, 1 or 0")]
        [InlineData("Date", "01/02/2024", "a date is written like 2026-01-22")]
        [InlineData("Date", "20240102", "a date is written like 2026-01-22")]
        [InlineData("Timestamp", "2024-01-02 03:04:05+01:00", "datetime2 has no time zone, so the offset would be lost")]
        [InlineData("Timestamp", "2024-01-02 03:04:05.12345678", "datetime2(7) keeps 7 digits of a second's fraction, and the value has more")]
        [InlineData("TimestampTz", "2024-01-02 03:04:05", "a datetimeoffset needs its offset from UTC, between -14:00 and +14:00, like 2026-01-22 15:19:01 +01:00")]
        [InlineData("Uuid", "6f9619ff8b86d011b42d00c04fc964ff", "a uniqueidentifier is written like 6F9619FF-8B86-D011-B42D-00C04FC964FF")]
        public async Task A_later_row_that_does_not_fit_the_type_names_its_place_and_leaves_nothing(string type, string value, string problem)
        {
            // Line 1 is the header, the second row has two lines; a batch of rows has been sent by then.
            var csv = "id,v,t\n1,,\"a\nb\"\n" + string.Concat(Enumerable.Repeat("2,,x\n", 6000)) + $"3,\"{value}\",x\n4,,x\n";
            var answer = await ImportAsync("Create", "later", New("id:Integer", $"v:{type}", "t:Text"), csv, hasHeader: true);

            Assert.Equal($"Line 6004, column v: {problem}. Choose nvarchar(max) for the column to keep its values as they are. The value is \"{value}\".", answer.Refusal);
            Assert.Equal(6004, answer.Line);
            Assert.Equal($"Line 1, column v: {problem}. Choose nvarchar(max) for the column to keep its values as they are. The value is \"{value}\".", await ScriptErrorAsync("Create", "later", New("v:" + type), $"\"{value}\"\n"));
        }

        [Fact]
        public async Task An_empty_value_is_NULL_or_an_empty_text_as_chosen()
        {
            await AssertScriptDoesTheSameAsync("Create", "empty", New("id:Integer", "t:Text"), "1,\n2,\" \"\n", emptyAsNull: false);
            AssertRows([["1", "|0"], ["2", Unicode(" ")]], await StoredAsync("dbo.empty"));
            Assert.Equal("Line 2, column id: int takes a whole number from -2147483648 to 2147483647. Choose nvarchar(max) for the column to keep its values as they are. The value is \"\".",
                (await ImportAsync("Create", "empty2", New("id:Integer", "t:Text"), "1,\n,x\n", emptyAsNull: false)).Refusal);
        }

        [Theory]
        // The last line without a line break, Windows line breaks, a byte order mark, and the ends of a file.
        [InlineData("﻿id,t\r\n1,a\r\n2,\"b\r\nc\"", 2)]
        [InlineData("id,t\n", 0)]
        [InlineData("id,t", 0)]
        public async Task Files_of_every_shape(string csv, int rows)
        {
            Assert.Equal(rows, (await ImportAsync("Create", "shape", New("id:Integer", "t:Text"), csv, hasHeader: true)).Completed);
            AssertRows(rows == 0 ? [] : [["1", Unicode("a")], ["2", Unicode("b\r\nc")]], await StoredAsync("dbo.shape"));
        }

        [Fact]
        public async Task Names_are_taken_exactly()
        {
            string[] names = ["a", "A", "with blank", "dot.ted", "br[ack]et", "quote\"'", "Ünï", new string('n', 128)];
            var table = "t.[x]'y;--";
            await RunAsync("CREATE SCHEMA [sch]].ema];");

            // The database is case-sensitive: "a" and "A" are two names, and so are two tables.
            await RunAsync($"CREATE TABLE [sch]].ema].{Quoted(table.ToUpperInvariant())} (x int);");
            Assert.Equal(1, (await ImportAsync("Create", table, New([.. names.Select(name => $"{name}:Integer")]), "1,2,3,4,5,6,7,8\n", schema: "sch].ema")).Completed);
            var stored = $"[sch]].ema].{Quoted(table)}";
            Assert.Equal(names, (await RowsAsync($"SELECT name FROM sys.columns WHERE object_id = OBJECT_ID({Literal(stored)}) ORDER BY column_id")).Select(row => row[0]));
            // The same names in another order, to the existing table.
            Assert.Equal(1, (await ImportAsync("Append", table, Existing([.. names.Reverse()]), "18,17,16,15,14,13,12,11\n", schema: "sch].ema")).Completed);
            AssertRows([["1", "2", "3", "4", "5", "6", "7", "8"], ["11", "12", "13", "14", "15", "16", "17", "18"]], await StoredAsync(stored));

            Assert.Contains("The table name can be at most 128 characters.", (await ImportAsync("Create", new string('n', 129), New("a:Integer"), "1\n")).Refusal);
            Assert.Contains("# makes a temporary table", (await ImportAsync("Create", "#t", New("a:Integer"), "1\n")).Refusal);
            Assert.Equal("Schema DBO does not exist in " + _database + ".", (await ImportAsync("Create", "x", New("a:Integer"), "1\n", schema: "DBO")).Refusal);
            Assert.Contains("already exists", (await ImportAsync("Create", "neighbour", New("id:Integer"), "1\n")).Refusal);
            Assert.Contains("was not found", (await ImportAsync("Append", "Neighbour", Existing("id"), "1\n")).Refusal);
            Assert.Contains("has no column named V", (await ImportAsync("Append", "neighbour", Existing("V"), "1\n")).Refusal);
        }

        // ---- An existing table ----

        [Fact]
        public async Task Every_type_of_an_existing_table_gets_exactly_the_files_value()
        {
            const string setup = """
                CREATE TYPE dbo.phone FROM nvarchar(25);
                GO
                CREATE TABLE dbo.types (id int NOT NULL PRIMARY KEY, ti tinyint, d decimal(9, 2), m money, sm smallmoney, f float, r real, b bit, da date, t time(3), dt datetime, sd smalldatetime, d2 datetime2(2),
                    o datetimeoffset(0), g uniqueidentifier, ch char(5), vc varchar(10) COLLATE Cyrillic_General_CI_AS, u varchar(8) COLLATE Latin1_General_100_CI_AS_SC_UTF8, tx text, nc nchar(3), nv nvarchar(5), nt ntext,
                    x xml, bi binary(2), vb varbinary(max), im image, ph dbo.phone, note nvarchar(10) DEFAULT N'none');
                """;
            await RunAsync(setup);
            var columns = Existing("id", "ti", "d", "m", "sm", "f", "r", "b", "da", "t", "dt", "sd", "d2", "o", "g", "ch", "vc", "u", "tx", "nc", "nv", "nt", "x", "bi", "vb", "im", "ph");
            var csv = Csv([
                ["007", "+255", "1234567.8", "-922337203685477.5808", "1.5e2", "1.7976931348623157E+308", "16777216", "on", "2024-02-01", "3:04", "1753-01-01 23:59:59.997", "2079-06-06 23:59", "2024-02-01T03:04:05.67", "2024-02-01 03:04:05-0330", "6f9619ff-8b86-d011-b42d-00c04fc964ff",
                    "ab", "жук ", "é🐞", "a\r\nb ", "ab", "ab🐞 ", "ж ", "<a>  <b x='1'/> </a>", "0x0A00", "0x", "0x00FF00", " +359 "],
                ["2", "0", "-0.01", "0.0001", "-214748.3648", "0.1", "0.1", "n", "0001-01-01", "23:59:59.999", "9999-12-31", "1900-01-01", "0001-01-01", "0001-01-01 00:00 +00:00", "00000000-0000-0000-0000-000000000000",
                    "", "", "", "", "", "", "", "", "0x0000", "0x00", "0x", ""],
                ["3", .. new string?[26]]
            ]);

            Assert.Equal(3, (await ImportAsync("Append", "types", columns, csv)).Completed);
            AssertRows([
                ["2", "0", "-0.01", "0.0001", "-214748.3648", "0.1", "0.1", "0", "0001-01-01", "23:59:59.999", "9999-12-31 00:00:00.000", "1900-01-01 00:00:00.000", "0001-01-01 00:00:00.00", "0001-01-01 00:00:00 +00:00", "00000000-0000-0000-0000-000000000000",
                    null, null, null, null, null, null, null, null, "0x0000", "0x00", "", null, "none|8"],
                ["3", .. new string?[26], "none|8"],
                ["7", "255", "1234567.80", "-922337203685477.5808", "150.0000", "1.7976931348623157E+308", "16777216", "1", "2024-02-01", "03:04:00.000", "1753-01-01 23:59:59.997", "2079-06-06 23:59:00.000", "2024-02-01 03:04:05.67", "2024-02-01 03:04:05 -03:30", "6F9619FF-8B86-D011-B42D-00C04FC964FF",
                    "ab   |5", "жук |4", "é🐞|6", "a\r\nb ", "ab |6", "ab🐞 |10", "ж ", "<a>  <b x=\"1\"/> </a>", "0x0A00", "", "0x00FF00", " +359 |12", "none|8"]
            ], await StoredAsync("dbo.types"));

            await RunAsync("DROP TABLE dbo.types;");
            await RunAsync("DROP TYPE dbo.phone;\nGO\n" + setup);
            await AssertScriptDoesTheSameAsync("Append", "types", columns, csv, setup[setup.IndexOf("CREATE TABLE", StringComparison.Ordinal)..]);
        }

        [Fact]
        public async Task A_value_that_an_existing_column_would_change_is_refused()
        {
            await RunAsync("""
                CREATE TABLE dbo.strict (id int NOT NULL, d decimal(5, 2), m money, sm smallmoney, o datetimeoffset(0), f float, r real, t time(0), dt datetime, sd smalldatetime, d2 datetime2(0), vc varchar(3) COLLATE Cyrillic_General_CI_AS,
                    u varchar(3) COLLATE Latin1_General_100_CI_AS_SC_UTF8, nv nvarchar(3), x xml, bi binary(2), vb varbinary(2));
                SET ANSI_PADDING OFF;
                ALTER TABLE dbo.strict ADD cut varchar(5), cutb varbinary(5);
                SET ANSI_PADDING ON;
                INSERT dbo.strict (id) VALUES (1);
                """);
            foreach (var (column, value, problem) in new (string, string, string)[]
            {
                ("id", "", "the column takes no NULL, and the file has no value here"),
                ("d", "1.005", "decimal(5,2) keeps 2 decimal places, and the value has more"),
                ("d", "1e3", "decimal(5,2) has room for 3 digits before the point, and the value has more"),
                ("d", "1,5", "decimal(5,2) takes a number with a point for the decimals and nothing else in it, like 1234.5"),
                ("m", "1.00001", "money keeps 4 decimal places, and the value has more"),
                // The edge of what the server takes, one step beyond it: it refuses these at the INSERT, without a place.
                ("m", "922337203685477.5808", "money takes numbers from -922337203685477.5808 to 922337203685477.5807"),
                ("m", "-922337203685477.5809", "money takes numbers from -922337203685477.5808 to 922337203685477.5807"),
                ("sm", "300000", "smallmoney takes numbers from -214748.3648 to 214748.3647"),
                ("o", "0001-01-01 00:00 +14:00", "datetimeoffset(0) takes moments whose time in UTC (the time minus the offset) is in the years 1 to 9999"),
                ("o", "9999-12-31 23:00 -02:00", "datetimeoffset(0) takes moments whose time in UTC (the time minus the offset) is in the years 1 to 9999"),
                ("f", "0.12345678901234567890", "float keeps about 15 digits and would change the value; write fewer digits"),
                ("r", "16777217", "real keeps about 7 digits and would change the value; write fewer digits"),
                ("t", "01:02:03.4", "time(0) keeps no digits of a second's fraction, and the value has more"),
                ("dt", "2024-01-02 03:04:05.001", "datetime keeps time in steps of .000, .003 and .007 seconds"),
                ("dt", "1752-12-31", "datetime takes dates from 1753-01-01 to 9999-12-31"),
                ("sd", "2079-06-07", "smalldatetime takes dates from 1900-01-01 to 2079-06-06"),
                ("d2", "2024-01-02 03:04:05.6", "datetime2(0) keeps no digits of a second's fraction, and the value has more"),
                ("vc", "é", "some of its characters don't exist in the column's character set (collation Cyrillic_General_CI_AS)"),
                ("vc", "жжжж", "it has 4 bytes, more than varchar(3) has room for"),
                ("u", "жж", "it has 4 bytes, more than varchar(3) has room for"),
                ("nv", "ab🐞", "it has 4 characters, more than nvarchar(3) has room for"),
                ("x", "<a>", XmlProblem),
                // SQL Server reads its own XML only: no encoding in the declaration (a text of characters has none to switch to), no DTD.
                ("x", "<?xml version='1.0' encoding='utf-8'?><a/>", XmlProblem),
                ("x", "<!DOCTYPE a [<!ELEMENT a ANY>]><a/>", XmlProblem),
                ("bi", "0x01", "binary(2) takes exactly 2 bytes, and the value has 1"),
                ("vb", "0x010203", "varbinary(2) takes at most 2 bytes, and the value has 3"),
                ("vb", "AQI=", "varbinary(2) takes bytes written like 0x0A1B"),
                ("cut", "a ", "the column keeps no blanks at the end of a value (it was made with ANSI_PADDING OFF)"),
                ("cutb", "0x0100", "the column keeps no zero bytes at the end of a value (it was made with ANSI_PADDING OFF)")
            })
            {
                var columns = column == "id" ? Existing("id", "d") : Existing("id", column);
                var csv = column == "id" ? $"5,1\n,2\n" : $"5,\n6,\"{value}\"\n7,\n";
                var expected = $"Line 2, column {column}: {problem}.{(value == "" ? "" : $" The value is \"{value}\".")}";
                Assert.Equal(expected, (await ImportAsync("Append", "strict", columns, csv)).Refusal);
                Assert.Equal(expected, await ScriptErrorAsync("Append", "strict", columns, csv));
            }
        }

        private const string XmlProblem = "SQL Server can't read it as XML (it must be well-formed, without a DTD, and its declaration can't name an encoding like utf-8)";

        [Fact]
        public async Task The_edges_of_money_and_of_a_moment_in_UTC_are_stored()
        {
            const string setup = "CREATE TABLE dbo.edges (id int NOT NULL PRIMARY KEY, m money, sm smallmoney, o datetimeoffset(7), p datetimeoffset(0));";
            await RunAsync(setup);
            await AssertScriptDoesTheSameAsync("Append", "edges", Existing("id", "m", "sm", "o", "p"), Csv([
                ["1", "922337203685477.5807", "214748.3647", "0001-01-01 14:00 +14:00", "0001-01-01 00:00 +00:00"],
                ["2", "-922337203685477.5808", "-214748.3648", "9999-12-31 21:59:59.9999999 -02:00", "9999-12-31 23:59:59 -00:00"],
                ["3", "0", "0", "9999-12-31 23:59:59.9999999Z", "0001-01-01 00:00 -14:00"]
            ]), setup);
            AssertRows([
                ["1", "922337203685477.5807", "214748.3647", "0001-01-01 14:00:00.0000000 +14:00", "0001-01-01 00:00:00 +00:00"],
                ["2", "-922337203685477.5808", "-214748.3648", "9999-12-31 21:59:59.9999999 -02:00", "9999-12-31 23:59:59 +00:00"],
                ["3", "0.0000", "0.0000", "9999-12-31 23:59:59.9999999 +00:00", "0001-01-01 00:00:00 -14:00"]
            ], await StoredAsync("dbo.edges"));
        }

        [Fact]
        public async Task The_files_columns_go_where_they_were_sent()
        {
            const string setup = "CREATE TABLE dbo.parts (id int IDENTITY(10, 5) PRIMARY KEY, a nvarchar(5), b nvarchar(5) DEFAULT N'dflt', total AS id * 2, version rowversion, [A] int, rest nvarchar(5));";
            await RunAsync(setup + " INSERT dbo.parts (a) VALUES (N'old');");
            // The file's third column goes nowhere, b isn't given, and the numbers come from the table, in the file's order.
            object[] columns = [Column(3, "a"), Column(0, "A"), Column(1, "rest")];
            var csv = string.Concat(Enumerable.Range(1, 7000).Select(i => $"{i},r{i % 1000},ignored,a{i % 1000}\n"));

            Assert.Equal(7000, (await ImportAsync("Append", "parts", columns, csv)).Completed);

            AssertRows([["10", "old", "dflt", "20", null, null], .. Enumerable.Range(1, 7000).Select(i => new string?[] { $"{10 + i * 5}", $"a{i % 1000}", "dflt", $"{20 + i * 10}", $"{i}", $"r{i % 1000}" })],
                await RowsAsync("SELECT CONVERT(varchar(20), id), a, b, total, [A], rest FROM dbo.parts ORDER BY id"));
        }

        [Fact]
        public async Task Numbers_for_an_identity_column_are_kept_and_the_next_number_moves_past_them()
        {
            const string setup = "CREATE TABLE dbo.numbered (id int IDENTITY PRIMARY KEY, v nvarchar(10));";
            await RunAsync(setup);
            await AssertScriptDoesTheSameAsync("Append", "numbered", Existing("id", "v"), "7,a\n3,b\n", setup);
            AssertRows([["3", "b|2"], ["7", "a|2"]], await StoredAsync("dbo.numbered"));
            await RunAsync("INSERT dbo.numbered VALUES (N'next');");
            Assert.Equal("8", await ScalarAsync("SELECT MAX(id) FROM dbo.numbered"));
        }

        [Fact]
        public async Task A_column_that_cannot_be_written_is_refused_before_the_file_is_sent()
        {
            await RunAsync("""
                CREATE TABLE dbo.closed (id int NOT NULL PRIMARY KEY, must int NOT NULL, total AS id * 2, version rowversion, h hierarchyid, g geography, v sql_variant, s1 int SPARSE, s2 int SPARSE, s xml COLUMN_SET FOR ALL_SPARSE_COLUMNS);
                CREATE TABLE dbo.period (id int NOT NULL PRIMARY KEY, since datetime2 GENERATED ALWAYS AS ROW START NOT NULL, until datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (since, until))
                    WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.period_history));
                GO
                CREATE VIEW dbo.a_view AS SELECT id FROM dbo.neighbour;
                GO
                CREATE XML SCHEMA COLLECTION dbo.shape AS N'<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="p" type="xs:decimal"/></xs:schema>';
                GO
                CREATE TABLE dbo.diverted (id int);
                CREATE TABLE dbo.shaped (x xml(dbo.shape));
                GO
                CREATE TRIGGER dbo.divert ON dbo.diverted INSTEAD OF INSERT AS RETURN;
                """);
            foreach (var (table, columns, problem) in new (string, string[], string)[]
            {
                ("closed", ["id", "must", "total"], "Column total is generated, so its values can't be imported."),
                ("closed", ["id", "must", "version"], "Column version is generated, so its values can't be imported."),
                ("closed", ["id", "must", "s"], "Column s is generated, so its values can't be imported."),
                ("period", ["id", "since"], "Column since is generated, so its values can't be imported."),
                ("closed", ["id", "must", "h"], "Column h has the type hierarchyid, whose values can't be imported from a file."),
                ("closed", ["id", "must", "g"], "Column g has the type geography, whose values can't be imported from a file."),
                ("closed", ["id", "must", "v"], "Column v has the type sql_variant, whose values can't be imported from a file."),
                ("closed", ["id"], "Column must of dbo.closed takes no NULL and has no default, so a column of the file must go into it."),
                ("shaped", ["x"], "Column x has an XML schema, and SQL Server rewrites values by it, so they can't be imported exactly."),
                ("diverted", ["id"], "Table dbo.diverted has a trigger that runs instead of an INSERT and decides what is stored, so an import couldn't say which rows are there."),
                ("a_view", ["id"], "Table dbo.a_view was not found.")
            })
            {
                var csv = string.Join(",", columns.Select(_ => "1")) + "\n";
                var answer = await ImportAsync("Append", table, Existing(columns), csv);
                Assert.Equal(table == "a_view" ? HttpStatusCode.NotFound : HttpStatusCode.BadRequest, answer.Status);
                Assert.Equal(problem, answer.Refusal);
            }
            // The period's columns fill themselves.
            Assert.Equal(1, (await ImportAsync("Append", "period", Existing("id"), "5\n")).Completed);
            Assert.Equal("5", await ScalarAsync("SELECT id FROM dbo.period"));
        }

        [Fact]
        public async Task A_rule_of_the_table_that_one_row_breaks_undoes_all()
        {
            await RunAsync("""
                CREATE TABLE dbo.ruled (id int NOT NULL PRIMARY KEY, parent int REFERENCES dbo.neighbour (id), amount int CONSTRAINT CK_amount CHECK (amount > 0));
                INSERT dbo.ruled VALUES (1, 1, 1);
                CREATE TABLE dbo.ignoring (id int NOT NULL, CONSTRAINT UQ_ignoring UNIQUE (id) WITH (IGNORE_DUP_KEY = ON));
                """);
            var many = string.Concat(Enumerable.Range(10, 6000).Select(i => $"{i},2,5\n"));
            Assert.Contains("Msg 2627, ", (await ImportAsync("Append", "ruled", Existing("id", "parent", "amount"), many + "1,1,1\n")).Refusal);
            Assert.Contains("Msg 547, ", (await ImportAsync("Append", "ruled", Existing("id", "parent", "amount"), many + "2,99,1\n")).Refusal);
            Assert.Contains("CK_amount", (await ImportAsync("Append", "ruled", Existing("id", "parent", "amount"), many + "2,1,0\n")).Refusal);
            Assert.Equal(6000, (await ImportAsync("Append", "ruled", Existing("id", "parent", "amount"), many)).Completed);
            Assert.Equal("6001", await ScalarAsync("SELECT COUNT(*) FROM dbo.ruled"));

            Assert.Equal("The table did not take 2 of the 4 rows: one of its indexes leaves out duplicates (IGNORE_DUP_KEY).", (await ImportAsync("Append", "ignoring", Existing("id"), "1\n2\n1\n2\n")).Refusal);
            var script = await ScriptAsync("Append", "ignoring", Existing("id"), "1\n2\n1\n2\n");
            Assert.Contains("did not take every row", (await Assert.ThrowsAsync<SqlException>(() => RunAsync(script))).Message);
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM dbo.ignoring"));
        }

        [Theory]
        // A trigger that writes elsewhere, with more rows than the import.
        [InlineData("INSERT dbo.log SELECT a.id FROM inserted a CROSS JOIN dbo.neighbour; SELECT 'a result'; PRINT 'a message';", null, 6000, 12000)]
        [InlineData("ROLLBACK;", "Msg 3609, ", 0, 0)]
        [InlineData("IF @@TRANCOUNT > 0 ROLLBACK; BEGIN TRANSACTION; INSERT dbo.log VALUES (-1);", "A trigger of dbo.watched rolled the import back.", 0, 0)]
        [InlineData("RAISERROR('No rows today', 16, 1); ROLLBACK;", "No rows today", 0, 0)]
        [InlineData("THROW 50001, 'Not now', 1;", "Not now", 0, 0)]
        [InlineData("INSERT dbo.log SELECT id FROM inserted; COMMIT;", null, 6000, 6000)]
        public async Task Triggers_run_and_cannot_split_the_import(string body, string? problem, int rows, int logged)
        {
            await RunAsync($"CREATE TABLE dbo.log (id int); CREATE TABLE dbo.watched (id int);\nGO\nCREATE TRIGGER dbo.watch ON dbo.watched AFTER INSERT AS {body}");
            var answer = await ImportAsync("Append", "watched", Existing("id"), string.Concat(Enumerable.Range(1, 6000).Select(i => $"{i}\n")), mayChange: ["dbo.log"]);
            if (problem is null)
            {
                Assert.Equal(rows, answer.Completed);
            }
            else
            {
                Assert.Contains(problem, answer.Refusal);
            }
            Assert.Equal($"{rows}", await ScalarAsync("SELECT COUNT(*) FROM dbo.watched"));
            Assert.Equal($"{logged}", await ScalarAsync("SELECT COUNT(*) FROM dbo.log"));
        }

        [Fact]
        public async Task A_trigger_that_commits_everything_itself_gets_no_promise()
        {
            await RunAsync("CREATE TABLE dbo.committing (id int);\nGO\nCREATE TRIGGER dbo.commit_all ON dbo.committing AFTER INSERT AS WHILE @@TRANCOUNT > 0 COMMIT;");
            var answer = await ImportAsync("Append", "committing", Existing("id"), "1\n2\n");
            Assert.True(answer.IsUnknown && !answer.Imported);
            Assert.Equal("A trigger of dbo.committing may have saved the rows before the import was checked, so it isn't known whether they are there. Look at dbo.committing before you import again: either all 2 rows were added, or none.", answer.Error);
            Assert.Equal("2", await ScalarAsync("SELECT COUNT(*) FROM dbo.committing"));

            // One row is not "all 1 rows".
            answer = await ImportAsync("Append", "committing", Existing("id"), "3\n");
            Assert.EndsWith("Look at dbo.committing before you import again: either the row was added, or it wasn't.", answer.Error);
        }

        // One of the database, when the table is made: it stays, without rows.
        [Fact]
        public async Task A_trigger_of_the_database_that_commits_the_new_table_gets_no_promise()
        {
            await RunAsync("CREATE TRIGGER commit_tables ON DATABASE FOR CREATE_TABLE AS WHILE @@TRANCOUNT > 0 COMMIT;");
            var answer = await ImportAsync("Create", "committed", New("id:Integer"), "1\n2\n");
            Assert.True(answer.IsUnknown && !answer.Imported);
            Assert.Equal("A trigger of the database may have saved the new table before the import was checked, so it isn't known whether it is there. Look at dbo.committed before you import again: it may be there without its rows.", answer.Error);
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM dbo.committed"));

            await RunAsync("DROP TRIGGER commit_tables ON DATABASE;\nGO\nCREATE TRIGGER no_tables ON DATABASE FOR CREATE_TABLE AS ROLLBACK;");
            answer = await ImportAsync("Create", "refused", New("id:Integer"), "1\n");
            Assert.False(answer.Imported || answer.IsUnknown);
            Assert.Null(await ScalarAsync("SELECT OBJECT_ID('dbo.refused')"));
        }

        // ---- While the file arrives ----

        // The provider directly, so that something can happen between two rows.
        private async Task<(long Rows, Exception? Error)> ImportSlowlyAsync(TableImportSpec spec, IEnumerable<string?[]> rows, Func<Task> before, CancellationToken ct = default, int? port = null)
        {
            async IAsyncEnumerable<string?[]> RowsThenAsync([EnumeratorCancellation] CancellationToken token = default)
            {
                foreach (var row in rows)
                {
                    yield return row;
                }
                await before();
                token.ThrowIfCancellationRequested();
                yield return ["0"];
            }

            await using var client = await new SqlServerProvider().ConnectAsync(new ConnectionSettings
            {
                ServerType = ServerType.MSSQLServer, ServerName = _fixture.Host, Port = port ?? _fixture.Port, UserName = _login, Password = Password, DatabaseName = _database
            }, [IPAddress.Loopback], _database);
            try
            {
                return (await client.TableImport.Import(spec, RowsThenAsync(ct), ct), null);
            }
            catch (Exception ex)
            {
                return (0, ex);
            }
        }

        private static TableImportSpec Spec(string table, TableImportMode mode, ImportColumnType? type = null)
            => new() { Schema = "dbo", Table = table, Mode = mode, Columns = [new ImportColumn("id", type)] };

        private static IEnumerable<string?[]> Numbers(int count) => Enumerable.Range(1, count).Select(i => new string?[] { $"{i}" });

        [Fact]
        public async Task The_table_is_neither_there_nor_locked_before_the_file_is()
        {
            await RunAsync("CREATE TABLE dbo.busy (id int);");
            var (rows, error) = await ImportSlowlyAsync(Spec("busy", TableImportMode.Append), Numbers(12_000),
                () => RunAsync("SET LOCK_TIMEOUT 0; INSERT dbo.busy VALUES (-1); ALTER TABLE dbo.busy ADD later int; ALTER TABLE dbo.busy DROP COLUMN later;"));
            Assert.Null(error);
            Assert.Equal(12_001, rows);
            Assert.Equal("12002", await ScalarAsync("SELECT COUNT(*) FROM dbo.busy"));

            // Someone takes the new table's name in between.
            (_, error) = await ImportSlowlyAsync(Spec("taken", TableImportMode.Create, ImportColumnType.Integer), Numbers(12_000),
                () => RunAsync("CREATE TABLE dbo.taken (id int); INSERT dbo.taken VALUES (-1);"));
            Assert.Contains("Msg 2714, ", Assert.IsType<TableImportFailedException>(error).Message);
            Assert.Equal("-1", await ScalarAsync("SELECT id FROM dbo.taken"));
        }

        [Theory]
        [InlineData("ALTER TABLE dbo.moving ALTER COLUMN id decimal(3, 0);")]
        [InlineData("ALTER TABLE dbo.moving ALTER COLUMN id real;")]
        public async Task A_table_that_changes_meanwhile_gets_nothing(string change)
        {
            await RunAsync("CREATE TABLE dbo.moving (id decimal(5, 2));");
            var (_, error) = await ImportSlowlyAsync(Spec("moving", TableImportMode.Append), [["1.25"], ["2.5"]], () => RunAsync(change));
            Assert.Equal("Someone changed the definition of dbo.moving during the import. Try again.", Assert.IsType<TableImportFailedException>(error).Message);
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM dbo.moving"));
        }

        [Fact]
        public async Task Stop_leaves_nothing_behind()
        {
            using var stop = new CancellationTokenSource();
            var (_, error) = await ImportSlowlyAsync(Spec("stopped", TableImportMode.Create, ImportColumnType.Integer), Numbers(12_000), stop.CancelAsync, stop.Token);
            Assert.IsAssignableFrom<OperationCanceledException>(error);
            Assert.Null(await ScalarAsync("SELECT OBJECT_ID('dbo.stopped')"));
            await AssertNoSessionsAsync();
        }

        // No connection of the import is kept, so nothing it has set or made can reach the next request.
        private async Task AssertNoSessionsAsync()
        {
            for (var i = 0; i < 100; i++)
            {
                if (await ScalarAsync($"SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE login_name = {Literal(_login)}") == "0")
                {
                    return;
                }
                await Task.Delay(50);
            }
            Assert.Fail("A connection of the import is still open.");
        }

        // A trigger that nobody looked for, because it wasn't there yet when the table was read: the marker of the guarded
        // transaction still says that something was committed. (One of the server, which the login can't see in the catalog,
        // takes this way too; not tried here, as it would be there for every test on this server.)
        [Fact]
        public async Task A_trigger_that_commits_and_was_made_during_the_upload_gets_no_promise_either()
        {
            await RunAsync("CREATE TABLE dbo.late (id int);");
            var (_, error) = await ImportSlowlyAsync(Spec("late", TableImportMode.Append), Numbers(2),
                () => RunAsync("CREATE TRIGGER dbo.late_commit ON dbo.late AFTER INSERT AS WHILE @@TRANCOUNT > 0 COMMIT;"));
            Assert.Equal("A trigger may have saved the rows before the import was checked, so it isn't known whether they are there. Look at dbo.late before you import again: either all 3 rows were added, or none.",
                Assert.IsType<ChangesKeptException>(error).Message);
            Assert.Equal("3", await ScalarAsync("SELECT COUNT(*) FROM dbo.late"));

            (_, error) = await ImportSlowlyAsync(Spec("late_new", TableImportMode.Create, ImportColumnType.Integer), Numbers(2),
                () => RunAsync("CREATE TRIGGER late_tables ON DATABASE FOR CREATE_TABLE AS WHILE @@TRANCOUNT > 0 COMMIT;"));
            Assert.Equal("A trigger may have saved the new table before the import was checked, so it isn't known whether it is there. Look at dbo.late_new before you import again: it may be there without its rows.",
                Assert.IsType<ChangesKeptException>(error).Message);
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM dbo.late_new"));
        }

        // The dialog has no Stop while the rows are written, so a lock that someone else holds must not hold the import for ever.
        [Fact]
        public async Task An_import_that_waits_for_a_lock_gives_up_and_leaves_nothing()
        {
            RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);
            await RunAsync("CREATE TABLE dbo.held (id int);");
            await using var holder = Connection(_database);
            await holder.OpenAsync();
            await new SqlCommand("BEGIN TRANSACTION; INSERT dbo.held WITH (TABLOCKX) VALUES (-1);", holder).ExecuteNonQueryAsync();

            await using var connection = Connection(_database);
            await connection.OpenAsync();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var error = await Assert.ThrowsAsync<TableImportFailedException>(
                () => new SqlServerTableImporter(connection, lockTimeoutMilliseconds: 1000).Import(Spec("held", TableImportMode.Append), Numbers(3).ToAsyncEnumerable()));
            Assert.Equal("A table or row that the import needs is locked by another session, and it was not free in time. Try again when it is free.", error.Message);
            Assert.InRange(clock.Elapsed, TimeSpan.FromMilliseconds(900), TimeSpan.FromSeconds(20));
            // The setting goes with the import, not with whoever gets the connection next.
            Assert.Equal(-1, await new SqlCommand("SELECT @@LOCK_TIMEOUT", connection).ExecuteScalarAsync() is int milliseconds ? milliseconds : -2);

            await new SqlCommand("ROLLBACK TRANSACTION;", holder).ExecuteNonQueryAsync();
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM dbo.held"));

            // Not held any more: the same import goes through, and takes the setting off again.
            await using var second = Connection(_database);
            await second.OpenAsync();
            Assert.Equal(3, await new SqlServerTableImporter(second, lockTimeoutMilliseconds: 1000).Import(Spec("held", TableImportMode.Append), Numbers(3).ToAsyncEnumerable()));
            Assert.Equal(-1, (int)(await new SqlCommand("SELECT @@LOCK_TIMEOUT", second).ExecuteScalarAsync())!);
            Assert.Equal("3", await ScalarAsync("SELECT COUNT(*) FROM dbo.held"));
        }

        [Theory]
        [InlineData("Create", false)]
        [InlineData("Create", true)]
        [InlineData("Append", false)]
        [InlineData("Append", true)]
        public async Task A_connection_that_breaks_at_any_moment_leaves_all_rows_or_none_and_the_answer_is_true(string mode, bool deliver)
        {
            var csv = string.Concat(Enumerable.Range(1, 100).Select(i => $"{i}\n"));
            var (unknown, failed) = (0, 0);
            for (var (moment, tries) = (1, 0); tries < 100; moment++, tries++)
            {
                await RunAsync($"DROP TABLE IF EXISTS dbo.broken; {(mode == "Append" ? "CREATE TABLE dbo.broken (id int); INSERT dbo.broken VALUES (-1);" : "")}");
                await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
                var connectionId = await ConnectAsync(proxy.Port);
                SqlConnection.ClearAllPools();
                proxy.Arm(moment, deliver);
                var answer = await ImportAsync(mode, "broken", mode == "Create" ? New("id:Integer") : Existing("id"), csv, connectionId: connectionId);

                var rows = await ScalarAsync("IF OBJECT_ID('dbo.broken') IS NULL SELECT NULL ELSE EXEC ('SELECT COUNT(*) FROM dbo.broken WHERE id > 0')");
                if (!proxy.HasBroken)
                {
                    Assert.Equal(100, answer.Completed);
                    Assert.Equal("100", rows);
                    if (unknown > 0)
                    {
                        break;
                    }
                    // The number of messages differs by one or two between imports, so the commit may have been missed.
                    moment -= 4;
                }
                else if (answer.IsUnknown)
                {
                    unknown++;
                    Assert.Equal("The connection to SQL Server broke while the rows were being saved, so it isn't known whether they are there. Look at dbo.broken before you import again: "
                        + (mode == "Create" ? "if the table is there, it is complete." : "either all 100 rows were added, or none."), answer.Error);
                    Assert.Equal(deliver ? "100" : mode == "Create" ? null : "0", rows);
                }
                else if (!answer.Imported)
                {
                    failed++;
                    // A broken connection is told as one, not with SqlBulkCopy's "Cannot access destination table".
                    Assert.DoesNotContain("destination table", answer.Error);
                    Assert.DoesNotContain("The value is", answer.Error);
                    Assert.Equal(mode == "Create" ? null : "0", rows);
                }
                else
                {
                    // The last goodbye broke.
                    Assert.Equal("100", rows);
                }
            }
            Assert.True(unknown > 0 && failed > 5, $"{unknown} unknown, {failed} failed");
        }

        // ---- Limits, rights, and chance ----

        [Fact]
        public async Task A_file_as_wide_as_a_table_can_be()
        {
            var names = Enumerable.Range(1, 1024).Select(i => $"c{i}").ToArray();
            var csv = string.Concat(Enumerable.Range(1, 150).Select(row => string.Join(",", names.Select((_, i) => i == 0 ? $"{row}" : $"{(row * i) % 100}")) + "\n"));
            await AssertScriptDoesTheSameAsync("Create", "wide", New([.. names.Select((name, i) => $"{name}:{(i < 900 ? "Integer" : "Text")}")]), csv);
            AssertRows([.. Enumerable.Range(1, 150).Select(row => names.Select((_, i) => i == 0 ? $"{row}" : i < 900 ? $"{(row * i) % 100}" : Unicode($"{(row * i) % 100}")).ToArray())], await StoredAsync("dbo.wide"));

            Assert.Equal("A table can have at most 1,024 columns in SQL Server, and 1,025 were chosen.",
                (await ImportAsync("Create", "wider", New([.. names.Append("c1025").Select(name => $"{name}:Integer")]), csv)).Refusal);
        }

        [Fact]
        public async Task Columns_that_the_database_has_as_one_name_are_refused()
        {
            SqlConnection.ClearAllPools();
            await RunAsync("master", $"ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; ALTER DATABASE {_database} COLLATE Latin1_General_CI_AI; ALTER DATABASE {_database} SET MULTI_USER;");
            Assert.Equal($"The column names Resume and résumé are the same name in {_database}.",
                (await ImportAsync("Create", "t", New("Resume:Text", "résumé:Text"), "1,2\n")).Refusal);
        }

        [Fact]
        public async Task Without_the_right_to_write_nothing_happens()
        {
            await RunAsync($"CREATE TABLE dbo.guarded (id int IDENTITY, v int); ALTER ROLE db_owner DROP MEMBER {_login}; ALTER ROLE db_datareader ADD MEMBER {_login};");
            Assert.Contains("Msg 262, ", (await ImportAsync("Create", "t", New("a:Integer"), "1\n")).Refusal);
            Assert.Contains("Msg 229, ", (await ImportAsync("Append", "guarded", Existing("v"), "1\n")).Refusal);
            await RunAsync($"GRANT INSERT ON dbo.guarded TO {_login};");
            Assert.Contains("Msg 1088, ", (await ImportAsync("Append", "guarded", Existing("id", "v"), "1,1\n")).Refusal);
            Assert.Equal(1, (await ImportAsync("Append", "guarded", Existing("v"), "1\n")).Completed);
        }

        [Fact]
        public async Task Values_at_random_come_back_as_they_were()
        {
            var seed = Random.Shared.Next();
            var random = new Random(seed);
            string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + random.Next(10))));
            string Number(int whole, int fraction) => (random.Next(2) == 0 ? "-" : "") + random.Next(1, 10) + Digits(random.Next(whole)) + (fraction == 0 ? "" : "." + Digits(fraction - 1) + random.Next(1, 10));
            string Text(string alphabet, int length) => string.Concat(Enumerable.Range(0, random.Next(1, length)).Select(_ => alphabet[random.Next(alphabet.Length)]));
            string Day() => new DateTime(random.NextInt64(DateTime.MaxValue.Ticks)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string Time(int digits) => new DateTime(random.NextInt64(TimeSpan.TicksPerDay)).ToString("HH:mm:ss." + new string('f', digits), CultureInfo.InvariantCulture);
            const string any = "abc ,;'\"\r\n\t\\$%@[]жλ漢é\u00A0\u0001";

            var rows = new List<string?[]>();
            for (var i = 1; i <= 500; i++)
            {
                string?[] values = [Number(9, 0), $"{random.NextInt64(long.MinValue, long.MaxValue)}", Number(28, 10), $"{random.Next(2)}", Day(), $"{Day()} {Time(7)}",
                    $"{Day()} {Time(7)} {(random.Next(2) == 0 ? "+" : "-")}0{random.Next(1, 10)}:{random.Next(60):00}", Guid.NewGuid().ToString().ToUpperInvariant(), Text(any, 60)];
                rows.Add([$"{i}", .. values.Select(value => random.Next(8) == 0 ? null : value)]);
            }
            string[] columns = ["id:Integer", "i:Integer", "b:BigInt", "d:Numeric", "o:Boolean", "day:Date", "at:Timestamp", "tz:TimestampTz", "g:Uuid", "t:Text"];
            await AssertScriptDoesTheSameAsync("Create", "chance", New(columns), Csv(rows));
            try
            {
                AssertRows([.. rows.Select(row => row.Select((value, i) => i == 9 && value is not null ? Unicode(value) : value).ToArray())], await StoredAsync("dbo.chance"));
            }
            catch (Exception ex)
            {
                throw new Xunit.Sdk.XunitException($"Seed {seed}: {ex.Message}");
            }
        }
    }
}
