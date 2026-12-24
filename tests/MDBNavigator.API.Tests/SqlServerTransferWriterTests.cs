using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;

namespace MDBNavigator.API.Tests
{
    // SQL Server's writing half of a copy between database types, directly against the fixture's SQL Server, with rows from a
    // source of the test's own (FakeTransferSource). Each test makes its own database and drops it. Every copy goes through CopyAsync,
    // which looks at the whole database before and after: a copy that fails leaves nothing, and none changes another table.
    // The app's login has French as its language, where 01/02 is the first of February and 1,5 is one and a half.
    [Collection(SqlServerCollection.Name)]
    public sealed class SqlServerTransferWriterTests : IAsyncLifetime
    {
        private const string Password = "Transfer-french-1";

        private readonly SqlServerAppFixture _fixture;
        private readonly string _database = $"transfer_{Guid.NewGuid():N}";
        private readonly string _login;

        public SqlServerTransferWriterTests(SqlServerAppFixture fixture)
        {
            _fixture = fixture;
            _login = $"{_database}_fr";
        }

        public async Task InitializeAsync()
        {
            // SqlServerClient sets SqlClient up for this process, which has to happen before its first SqlConnection.
            RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);
            // Not case-sensitive, and with another collation than the server's and tempdb's.
            await RunAsync("master", $"CREATE DATABASE {_database} COLLATE Polish_CI_AS;\nGO\nALTER DATABASE {_database} SET RECOVERY SIMPLE;\nGO\n"
                + $"CREATE LOGIN {_login} WITH PASSWORD = '{Password}', DEFAULT_LANGUAGE = French;");
            await RunAsync($"CREATE USER {_login} FOR LOGIN {_login}; ALTER ROLE db_owner ADD MEMBER {_login};\nGO\n"
                + "CREATE TABLE dbo.neighbour (id int IDENTITY PRIMARY KEY, v nvarchar(10)); INSERT dbo.neighbour VALUES (N'a'), (NULL);");
        }

        public async Task DisposeAsync()
        {
            SqlConnection.ClearAllPools();
            await RunAsync("master", $"ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {_database}; DROP LOGIN {_login};");
        }

        // ---- Helpers ----

        private SqlConnection Connection(string database) => new(new SqlConnectionStringBuilder
        {
            DataSource = $"tcp:{_fixture.Host},{_fixture.Port}", UserID = SqlServerAppFixture.SaUser, Password = SqlServerAppFixture.SaPassword,
            InitialCatalog = database, TrustServerCertificate = true, ApplicationName = "MDBNavigator tests"
        }.ConnectionString);

        private async Task RunAsync(string database, string sql)
        {
            await using var connection = Connection(database);
            await connection.OpenAsync();
            foreach (var batch in sql.Replace("\r\n", "\n").Split("\nGO\n"))
            {
                await using var command = new SqlCommand(batch, connection) { CommandTimeout = 300 };
                await command.ExecuteNonQueryAsync();
            }
        }

        private Task RunAsync(string sql) => RunAsync(_database, sql);

        // The rows, each as one text; NULL as "<null>".
        private async Task<List<string>> RowsAsync(string sql)
        {
            await using var connection = Connection(_database);
            await connection.OpenAsync();
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 300 };
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "<null>" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
            }
            return rows;
        }

        private async Task<string> ScalarAsync(string sql) => (await RowsAsync(sql)).Single();

        // A table's rows in shared texts, by what each column really is, ordered by the first column.
        private async Task<List<string?[]>> StoredAsync(string table)
        {
            await using var connection = Connection(_database);
            await connection.OpenAsync();
            return await SqlServerRows.ReadAsync(connection, table);
        }

        // Every table but one with its rows, and every object with its last change.
        private async Task<string> StateAsync(string except)
        {
            var id = $"ISNULL(OBJECT_ID(N'{except.Replace("'", "''")}'), -1)";
            var tables = await RowsAsync($"SELECT QUOTENAME(s.name) + '.' + QUOTENAME(t.name) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE t.object_id <> {id} ORDER BY t.object_id");
            var rows = new List<string>();
            foreach (var table in tables)
            {
                rows.Add(table);
                rows.AddRange((await StoredAsync(table)).Select(row => string.Join('|', row)));
            }
            rows.AddRange(await RowsAsync($"SELECT name, type, CONVERT(varchar(30), modify_date, 126) FROM sys.objects WHERE is_ms_shipped = 0 AND object_id <> {id} AND parent_object_id <> {id} ORDER BY object_id"));
            return string.Join('\n', rows);
        }

        private static SharedColumn Column(string name, SharedType type, int? key = null, bool nullable = true, bool numbered = false)
            => new() { Name = name, Type = type, SourceType = "its type", IsNullable = nullable && key is null, KeyPosition = key, IsNumbered = numbered };

        private static SharedTable Table(params SharedColumn[] columns) => new() { Schema = "public", Name = "source", Columns = columns, EstimatedRows = 7 };

        private async Task<SqlServerClient> ConnectAsync(string? login = null, int? port = null)
            => (SqlServerClient)await new SqlServerProvider().ConnectAsync(new ConnectionSettings
            {
                ServerType = ServerType.MSSQLServer, ServerName = _fixture.Host, Port = port ?? _fixture.Port,
                UserName = login ?? _login, Password = Password, DatabaseName = _database
            }, [IPAddress.Loopback], _database);

        private static TableCopySpec Spec(string table, TableCopyMode mode = TableCopyMode.Create, string schema = "dbo") => new()
        {
            SourceSchema = "public", SourceTable = "source", TargetSchema = schema, TargetTable = table, Mode = mode
        };

        private static string Name(TableCopySpec spec) => $"[{spec.TargetSchema.Replace("]", "]]")}].[{spec.TargetTable.Replace("]", "]]")}]";

        private sealed record Outcome(TableCopyResult? Result, Exception? Error, IReadOnlyList<long> Progress, TableCopyStarted? Started)
        {
            // The number of SQL Server's own error: its text is in the login's language.
            public int ServerError => Assert.IsType<SqlException>(Error).Number;
            public TableCopyResult Completed => Result ?? throw new Xunit.Sdk.XunitException($"The copy failed: {Error}");
            // The text for the user of a copy that was refused or failed.
            public string Refusal => Error switch
            {
                TransferValueException value => value.MessageWithValue,
                InvalidScriptException or SqlException or DatabaseObjectNotFoundException => Error.Message,
                _ => throw new Xunit.Sdk.XunitException($"Not the expected kind of outcome: {Error?.ToString() ?? "completed"}")
            };
        }

        private async Task<Outcome> CopyAsync(ITableTransferSource source, TableCopySpec spec, Func<Task>? onStarted = null, CancellationToken ct = default, string? login = null,
            Action<SqlServerClient>? connected = null)
        {
            var target = Name(spec);
            var before = await StateAsync(target);
            var isThere = await ScalarAsync($"SELECT OBJECT_ID(N'{target.Replace("'", "''")}')") != "<null>";
            var rowsBefore = isThere ? await StoredAsync(target) : null;

            var progress = new ConcurrentQueue<long>();
            TableCopyStarted? startedWith = null;
            Outcome outcome;
            await using (var client = await ConnectAsync(login))
            {
                connected?.Invoke(client);
                try
                {
                    var result = await client.TransferWriter.Write(source, spec, async started =>
                    {
                        startedWith = started;
                        await (onStarted?.Invoke() ?? Task.CompletedTask);
                    }, rows =>
                    {
                        progress.Enqueue(rows);
                        return Task.CompletedTask;
                    }, ct);
                    outcome = new Outcome(result, null, [.. progress], startedWith);
                }
                catch (Exception ex)
                {
                    outcome = new Outcome(null, ex, [.. progress], startedWith);
                }
            }

            Assert.False(source is FakeTransferSource { IsReading: true }, "The writer still read from the source.");
            Assert.Equal(before, await StateAsync(target));
            if (outcome.Error is not null and not ChangesKeptException)
            {
                // Whatever went wrong: nothing was written, and no table was made.
                Assert.Equal(isThere, await ScalarAsync($"SELECT OBJECT_ID(N'{target.Replace("'", "''")}')") != "<null>");
                if (isThere)
                {
                    Assert.Equal(rowsBefore, await StoredAsync(target));
                }
            }
            return outcome;
        }

        private async Task<TransferReview> ReviewAsync(SharedTable table, TableCopySpec spec)
        {
            await using var client = await ConnectAsync();
            return await client.TransferWriter.Review(table, spec);
        }

        // ---- A new table ----

        private static readonly SharedTable AllTypes = Table(
            Column("id", SharedType.Int32, key: 1), Column("bo", SharedType.Boolean), Column("i2", SharedType.Int16), Column("i4", SharedType.Int32), Column("i8", SharedType.Int64),
            Column("de", SharedType.Decimal()), Column("d5", SharedType.Decimal(5, 2)), Column("d38", SharedType.Decimal(38, 0)), Column("d99", SharedType.Decimal(60, 38)),
            Column("f4", SharedType.Float32), Column("f8", SharedType.Float64),
            Column("te", SharedType.Text()), Column("t0", SharedType.Text(0)), Column("t5", SharedType.Text(5)), Column("t4000", SharedType.Text(4000)), Column("t4001", SharedType.Text(4001)),
            Column("by", SharedType.Binary()), Column("b0", SharedType.Binary(0)), Column("b3", SharedType.Binary(3)), Column("b8001", SharedType.Binary(8001)),
            Column("da", SharedType.Date), Column("ti", SharedType.Time(7)), Column("t_0", SharedType.Time(0)), Column("dt", SharedType.DateTime(7)), Column("dt3", SharedType.DateTime(3)),
            Column("ins", SharedType.Instant(7)), Column("in6", SharedType.Instant(6)), Column("uu", SharedType.Uuid), Column("js", SharedType.Json));

        // The largest and the smallest, the empty values, the ones that are easily changed, NULLs.
        private static readonly string?[][] AllValues =
        [
            ["1", "true", "32767", "2147483647", "9223372036854775807",
                "9999999999999999999999999999.9999999999", "999.99", "99999999999999999999999999999999999999", "0.99999999999999999999999999999999999999",
                "3.4028235E+38", "1.7976931348623157E+308",
                "a'b\\c \U0001F600 漢字 ж\t\r\n\u0001 end  ", "", "ab\U0001F600 ", new string('x', 4000), new string('ż', 4001),
                "00FF00", "", "0A0B00", string.Concat(Enumerable.Repeat("AB", 8001)),
                "9999-12-31", "23:59:59.9999999", "23:59:59", "9999-12-31 23:59:59.9999999", "9999-12-31 23:59:59.999",
                "9999-12-31 23:59:59.9999999+00:00", "2026-12-23 13:45:07.123456-09:30", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "{\"b\":1, \"a\":2, \"b\":[null,  1.50,\"\U0001F600\"]}"],
            ["2", "false", "-32768", "-2147483648", "-9223372036854775808",
                "-9999999999999999999999999999.9999999999", "-999.99", "-99999999999999999999999999999999999999", "-0.00000000000000000000000000000000000001",
                "-3.4028235E+38", "-1.7976931348623157E+308",
                new string((char)0, 1) + "NUL", "", "     ", "\u00a0", "\n",
                "00", "", "00", "00",
                "0001-01-01", "00:00:00", "00:00:00", "0001-01-01 00:00:00", "0001-01-01 00:00:00.001",
                "0001-01-01 14:00:00+14:00", "9999-12-31 09:59:59.999999-14:00", "00000000-0000-0000-0000-000000000000", " null "],
            ["3", "true", "0", "0", "0", "0", "0", "0", "0", "-0", "-0", "", "", "", "", "", "", "", "", "",
                "2024-02-29", "00:00:00.0000001", "12:00:00", "2026-01-02 03:04:05.1", "2026-01-02 03:04:05.12", "2026-01-02 03:04:05.0000001+05:30", "2026-01-02 03:04:05+02:00",
                "ffffffff-ffff-ffff-ffff-ffffffffffff", "1.50"],
            ["4", "false", "-1", "-1", "-1", "0.0000000001", "0.1", "1", "0.1", "1.1754944E-38", "2.2250738585072014E-308", " ", "", " a", "a ", "a", "FF", "", "FFFFFF", "",
                "1752-12-31", "01:02:03.04", "01:02:03", "1582-10-10 01:02:03", "1899-12-31 00:00:00", "1899-12-31 23:59:59.9999999+00:00", "1970-01-01 00:00:00+00:00",
                "01234567-89ab-cdef-0123-456789abcdef", "\"\""],
            ["5", "false", "1", "1", "1", "1000", "100", "1000", "0.5", "0.1", "0.1", "1,5", "", "01/02", "NULL", "0x00", "", "", "", "", "2026-02-01", "12:00:00", "12:00:00", "2026-02-01 00:00:00", "2026-02-01 00:00:00",
                "2026-02-01 00:00:00-01:00", "2026-02-01 00:00:00+00:00", "01234567-89ab-cdef-0123-456789abcdef", "[]"],
            ["6", .. new string?[28]]
        ];

        [Fact]
        public async Task Every_shared_type_arrives_as_it_was_in_a_new_table()
        {
            Assert.All(AllValues, row => Assert.Equal(row, row.Select((text, i) => text is null ? null : SharedValue.Read(AllTypes.Columns[i].Type, text).Text)));

            var outcome = await CopyAsync(new FakeTransferSource(AllTypes, AllValues), Spec("all_types"));

            Assert.Equal(AllValues.Length, outcome.Completed.RowsCopied);
            Assert.Equal(AllValues, await StoredAsync("dbo.all_types"));
            Assert.Equal(["int", "bit", "smallint", "int", "bigint", "decimal(38,10)", "decimal(5,2)", "decimal(38,0)", "decimal(38,38)", "real", "float", "nvarchar(max)", "nvarchar(1)", "nvarchar(5)", "nvarchar(4000)",
                "nvarchar(max)", "varbinary(max)", "varbinary(1)", "varbinary(3)", "varbinary(max)", "date", "time(7)", "time(0)", "datetime2(7)", "datetime2(3)", "datetimeoffset(7)", "datetimeoffset(6)", "uniqueidentifier", "nvarchar(max)"],
                (await ReviewAsync(AllTypes, Spec("other"))).Columns.Select(column => column.TargetType));
            // The offset itself, not only the moment.
            Assert.Equal("840", await ScalarAsync("SELECT DATEPART(tzoffset, ins) FROM dbo.all_types WHERE id = 2"));
        }

        private const string DefinitionOf = """
            SELECT c.name, TYPE_NAME(c.user_type_id), c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, c.collation_name, i.type_desc, ic.key_ordinal
            FROM sys.columns c LEFT JOIN sys.indexes i ON i.object_id = c.object_id AND i.is_primary_key = 1
            LEFT JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.column_id = c.column_id
            WHERE c.object_id = OBJECT_ID(N'
            """;

        [Fact]
        public async Task The_reviews_statement_makes_the_same_table_as_the_copy()
        {
            var table = Table([.. AllTypes.Columns.Skip(1), Column("line]\n--no", SharedType.Int64, key: 2), Column("Order Id", SharedType.Text(20), key: 1), Column("n", SharedType.Int32, nullable: false)]);
            string?[] row = [.. AllValues[0].Skip(1), "5", "x", "1"];

            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [row]), Spec("copied"))).Completed.RowsCopied);
            await RunAsync((await ReviewAsync(table, Spec("by_script"))).CreateTable!);

            var made = await RowsAsync(DefinitionOf.TrimEnd() + "dbo.copied') ORDER BY c.column_id");
            Assert.Equal(made, await RowsAsync(DefinitionOf.TrimEnd() + "dbo.by_script') ORDER BY c.column_id"));
            Assert.Equal(["line]\n--no|bigint|8|19|0|False|False|<null>|CLUSTERED|2", "Order Id|nvarchar|40|0|0|False|False|Polish_CI_AS|CLUSTERED|1", "n|int|4|10|0|False|False|<null>|CLUSTERED|<null>"], made.TakeLast(3));
        }

        [Fact]
        public async Task Names_are_kept_as_they_are()
        {
            await RunAsync("CREATE SCHEMA [My] \"schema's. 漢]]];".Replace("My]", "My]]"));
            const string schema = "My] \"schema's. 漢]";
            var table = Table(Column("id.x", SharedType.Int32, key: 1), Column("a]b", SharedType.Int32), Column(" c ", SharedType.Int32), Column("select", SharedType.Int32), Column("x'y\"z\r\n", SharedType.Int32),
                Column("[", SharedType.Int32), Column(" ", SharedType.Int32), Column(new string('漢', 128), SharedType.Int32));

            foreach (var name in new[] { "a.b]c 'd' [e] \U0001F600", new string('漢', 128), " " })
            {
                var outcome = await CopyAsync(new FakeTransferSource(table, [["1", "2", "3", "4", "5", "6", "7", "8"]]), Spec(name, schema: schema));
                Assert.Equal(1, outcome.Completed.RowsCopied);
            }
            Assert.Equal(3 * table.Columns.Count, int.Parse(await ScalarAsync($"SELECT COUNT(*) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id WHERE SCHEMA_NAME(t.schema_id) = N'{schema.Replace("'", "''")}'"), CultureInfo.InvariantCulture));
        }

        [Fact]
        public async Task What_speaks_against_a_new_table_is_in_the_review_and_nothing_is_read()
        {
            var table = Table(Column("id", SharedType.Int32, key: 1));
            async Task<string?> BlockerAsync(SharedTable source, TableCopySpec spec)
            {
                var blocker = (await ReviewAsync(source, spec)).Blocker;
                var rows = new FakeTransferSource(source, [["1"]]);
                var outcome = await CopyAsync(rows, spec);
                Assert.Equal(blocker, outcome.Refusal);
                Assert.Null(outcome.Started);
                Assert.Null(rows.Asked);
                return blocker;
            }

            Assert.Equal($"Something named dbo.neighbour already exists in {_database}. Choose another name, or add the rows to it if it is a table.", await BlockerAsync(table, Spec("neighbour")));
            Assert.Equal($"Something named dbo.NEIGHBOUR already exists in {_database}. Choose another name, or add the rows to it if it is a table.", await BlockerAsync(table, Spec("NEIGHBOUR")));
            Assert.Equal($"Schema nowhere does not exist in {_database}.", await BlockerAsync(table, Spec("t", schema: "nowhere")));
            Assert.Equal("A name that begins with # makes a temporary table, which would be gone right after the copy.", await BlockerAsync(table, Spec("#t")));
            Assert.Equal($"The column names ID and id are the same name in {_database}.", await BlockerAsync(Table(Column("id", SharedType.Int32), Column("ID", SharedType.Int32)), Spec("t")));
            Assert.Equal("No column of the table can be copied.", await BlockerAsync(Table(), Spec("t")));
            Assert.Equal("A table can have at most 1,024 columns in SQL Server, and this one has 1,025.",
                await BlockerAsync(Table([.. Enumerable.Range(0, 1025).Select(i => Column($"c{i}", SharedType.Int32))]), Spec("t")));
        }

        [Fact]
        public async Task A_table_as_wide_as_it_can_be()
        {
            var table = Table([.. Enumerable.Range(0, 1024).Select(i => Column($"c{i}", i == 0 ? SharedType.Int32 : SharedType.Text(10), key: i == 0 ? 1 : null))]);
            var rows = Enumerable.Range(1, 1200).Select(row => Enumerable.Range(0, 1024).Select(i => i == 0 ? $"{row}" : i % 3 == 0 ? null : $"{i % 10}").ToArray()).ToArray();

            Assert.Equal(1200, (await CopyAsync(new FakeTransferSource(table, rows), Spec("wide"))).Completed.RowsCopied);
            Assert.Equal(rows, await StoredAsync("dbo.wide"));
        }

        [Fact]
        public async Task A_table_without_rows_is_made_with_its_key()
        {
            var outcome = await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int32, key: 1), Column("v", SharedType.Text()))), Spec("empty"));

            Assert.Equal(0, outcome.Completed.RowsCopied);
            Assert.Equal("1", await ScalarAsync("SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.empty') AND is_primary_key = 1"));
        }

        [Fact]
        public async Task The_result_has_the_reviews_words_and_those_of_the_rows()
        {
            var table = new SharedTable
            {
                Schema = "public", Name = "source", EstimatedRows = 7, Columns = [Column("id", SharedType.Int32, key: 1, numbered: true), Column("v", SharedType.Json)],
                LeftOut = [new LeftOutColumn("shape", "geometry", "it has no text form", false)], Remarks = [new TransferRemark(TransferRemarkWeight.Loss, "Said by the source.")]
            };
            var review = await ReviewAsync(table, Spec("t"));

            var outcome = await CopyAsync(new FakeTransferSource(table, [["1", "{}"], ["2", null]]), Spec("t"));

            Assert.Equal([.. review.Notes(), "Said by the rows."], outcome.Completed.Notes);
            Assert.Equal(["Said by the source.", "Column id: SQL Server numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands.",
                "Column v: JSON is stored as text, character by character. SQL Server doesn't check later values.", "Column shape: Not copied: it has no text form.", "Said by the rows."], outcome.Completed.Notes);
            Assert.Equal(7, outcome.Started!.EstimatedRows);
            Assert.Empty(outcome.Completed.SkippedColumns);
        }

        // ---- Automatic numbering ----

        // The copied rows, and the number of the next one. Without a key a number can come twice.
        [Theory]
        [InlineData("smallint", "71", "5", "70", "3")]
        [InlineData("int", "1", "-5", "-50")]
        [InlineData("int", "1", "0")]
        [InlineData("int", "1")]
        [InlineData("bigint", "9223372036854775807", "9223372036854775806", "9223372036854775806")]
        [InlineData("decimal(20,0)", "18446744073709551616", "18446744073709551615")]
        public async Task A_new_table_goes_on_numbering_after_the_copied_rows(string type, string next, params string[] copied)
        {
            var shared = type switch { "smallint" => SharedType.Int16, "int" => SharedType.Int32, "bigint" => SharedType.Int64, _ => SharedType.Decimal(20, 0) };
            var hasTwins = copied.Distinct().Count() < copied.Length;
            var table = Table(Column("id", shared, key: hasTwins ? null : 1, nullable: false, numbered: true), Column("v", SharedType.Int32));

            var outcome = await CopyAsync(new FakeTransferSource(table, [.. copied.Select(number => new[] { number, "0" })]), Spec("numbered"));

            Assert.Equal(copied.Length, outcome.Completed.RowsCopied);
            Assert.Equal(copied.OrderBy(number => decimal.Parse(number, CultureInfo.InvariantCulture)), await RowsAsync("SELECT id FROM dbo.numbered ORDER BY id"));
            await RunAsync("INSERT dbo.numbered (v) VALUES (1)");
            Assert.Equal(next, await ScalarAsync("SELECT id FROM dbo.numbered WHERE v = 1"));
            Assert.Equal(type, (await ReviewAsync(table, Spec("other"))).Columns[0].TargetType);
        }

        // Two numbered columns, and one that can be NULL. An error in the last row leaves nothing (CopyAsync looks).
        [Fact]
        public async Task What_cannot_be_an_identity_is_a_plain_number_with_its_values()
        {
            var table = Table(Column("a", SharedType.Int32, nullable: false, numbered: true), Column("n", SharedType.Int32, numbered: true), Column("id", SharedType.Int32, key: 1, numbered: true));

            Assert.Equal(2, (await CopyAsync(new FakeTransferSource(table, [["7", null, "1"], ["7", "8", "2"]]), Spec("several"))).Completed.RowsCopied);
            Assert.Equal(["7|<null>|1", "7|8|2"], await RowsAsync("SELECT a, n, id FROM dbo.several ORDER BY id"));
            Assert.Equal(["a|False", "n|False", "id|True"], await RowsAsync("SELECT name, is_identity FROM sys.columns WHERE object_id = OBJECT_ID('dbo.several') ORDER BY column_id"));

            Assert.Equal(1505, (await CopyAsync(new FakeTransferSource(table, [["7", null, "1"], ["7", "8", "1"]]), Spec("twice"))).ServerError);
        }

        // The way of Open as script: the table by hand, and then the rows added to it.
        [Fact]
        public async Task The_reviews_table_goes_on_numbering_after_rows_that_are_added()
        {
            var table = Table(Column("id", SharedType.Int32, key: 1, numbered: true), Column("v", SharedType.Int32));
            await RunAsync((await ReviewAsync(table, Spec("scripted"))).CreateTable!);

            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [["41", "0"]]), Spec("scripted", TableCopyMode.Append))).Completed.RowsCopied);

            await RunAsync("INSERT dbo.scripted (v) VALUES (1)");
            Assert.Equal("42", await ScalarAsync("SELECT id FROM dbo.scripted WHERE v = 1"));
        }

        // Written numbers move an identity, but no sequence.
        [Fact]
        public async Task A_sequence_that_numbers_an_existing_table_is_said()
        {
            await RunAsync("CREATE SEQUENCE dbo.[Its numbers] AS int START WITH 1;\nGO\nCREATE TABLE dbo.target (id int DEFAULT (NEXT VALUE FOR dbo.[Its numbers]), twice int DEFAULT (NEXT VALUE FOR dbo.[Its numbers] * 2), v int);");
            var table = Table(Column("id", SharedType.Int32), Column("twice", SharedType.Int32), Column("v", SharedType.Int32));

            var outcome = await CopyAsync(new FakeTransferSource(table, [["1", "1", "0"]]), Spec("target", TableCopyMode.Append));

            Assert.Equal(["Column id: The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken.", "Said by the rows."], outcome.Completed.Notes);
            await RunAsync("INSERT dbo.target (v) VALUES (1)");
            Assert.Equal(["1|0", "1|1"], await RowsAsync("SELECT id, v FROM dbo.target ORDER BY v"));
        }

        // ---- The primary key ----

        [Theory]
        [InlineData(450, "CLUSTERED")]
        [InlineData(451, "NONCLUSTERED")]
        [InlineData(850, "NONCLUSTERED")]
        [InlineData(851, "<null>")]
        [InlineData(4001, "<null>")]
        public async Task The_key_is_as_wide_as_SQL_Server_takes_it(int length, string expected)
        {
            // The longest value that the column takes: a key that SQL Server only warned about would fail with it.
            var row = new[] { new string('x', Math.Min(length, 4000)), "1" };
            var outcome = await CopyAsync(new FakeTransferSource(Table(Column("k", SharedType.Text(length), key: 1), Column("v", SharedType.Int32)), [row]), Spec("keyed"));

            Assert.Equal(1, outcome.Completed.RowsCopied);
            Assert.Equal(expected, await ScalarAsync("SELECT MAX(type_desc) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.keyed') AND is_primary_key = 1"));
        }

        [Fact]
        public async Task The_width_of_a_key_is_SQL_Servers()
        {
            SharedType[] types = [SharedType.Boolean, SharedType.Int16, SharedType.Int32, SharedType.Int64, SharedType.Float32, SharedType.Float64, SharedType.Date, SharedType.Uuid, SharedType.Text(7), SharedType.Binary(7),
                .. Enumerable.Range(1, 38).Select(p => SharedType.Decimal(p, 0)), .. Enumerable.Range(0, 8).SelectMany(p => new[] { SharedType.Time(p), SharedType.DateTime(p), SharedType.Instant(p) })];
            var table = Table([.. types.Select((type, i) => Column($"c{i}", type))]);
            var plan = SqlServerTransferSql.Create(table, "dbo", "widths", _database, new SqlServerNewTable(true, false, false), null);
            await RunAsync(plan.Review.CreateTable!);

            Assert.Equal(await RowsAsync("SELECT max_length FROM sys.columns WHERE object_id = OBJECT_ID('dbo.widths') ORDER BY column_id"),
                plan.Columns.Select(column => SqlServerTransferSql.KeyBytes(column.Target)!.Value.ToString(CultureInfo.InvariantCulture)));
        }

        [Theory]
        [InlineData("a", "A")]
        [InlineData("a", "a ")]
        public async Task Two_keys_that_are_one_for_SQL_Server_undo_all(string one, string other)
        {
            var outcome = await CopyAsync(new FakeTransferSource(Table(Column("k", SharedType.Text(20), key: 1)), [[one], [other]]), Spec("keyed"));

            Assert.Equal(1505, outcome.ServerError);
        }

        // ---- Values that stop the copy ----

        public static TheoryData<string, string, string, string, string> RefusedByANewTable => new()
        {
            { nameof(SharedTypeKind.Decimal), "", "1.00000000001", "decimal(38,10)", "decimal(38,10) keeps 10 decimal places, and the value has more" },
            { nameof(SharedTypeKind.Decimal), "", "10000000000000000000000000000", "decimal(38,10)", "decimal(38,10) has room for 28 digits before the point, and the value has more" },
            { nameof(SharedTypeKind.Decimal), "39,0", "100000000000000000000000000000000000000", "decimal(38,0)", "decimal(38,0) has room for 38 digits before the point, and the value has more" },
            { nameof(SharedTypeKind.Decimal), "50,45", "0.000000000000000000000000000000000000001", "decimal(38,38)", "decimal(38,38) keeps 38 decimal places, and the value has more" },
            { nameof(SharedTypeKind.Float64), "", "NaN", "float", "float takes a number with a point for the decimals, like 1234.5 or 1.5E-10" },
            { nameof(SharedTypeKind.Float64), "", "-Infinity", "float", "float takes a number with a point for the decimals, like 1234.5 or 1.5E-10" },
            { nameof(SharedTypeKind.Float64), "", "5E-324", "float", "the number is too large or too close to zero for float" },
            { nameof(SharedTypeKind.Float32), "", "1E-45", "real", "the number is too large or too close to zero for real" },
            { nameof(SharedTypeKind.Text), "3", "\U0001F600\U0001F600", "nvarchar(3)", "it has 4 characters, more than nvarchar(3) has room for" }
        };

        [Theory]
        [MemberData(nameof(RefusedByANewTable))]
        public async Task A_value_that_the_new_column_cannot_hold_stops_the_copy(string kind, string limits, string value, string type, string problem)
        {
            var numbers = limits.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(number => int.Parse(number, CultureInfo.InvariantCulture)).ToArray();
            var shared = kind switch
            {
                nameof(SharedTypeKind.Decimal) => numbers.Length == 0 ? SharedType.Decimal() : SharedType.Decimal(numbers[0], numbers[1]),
                nameof(SharedTypeKind.Float64) => SharedType.Float64,
                nameof(SharedTypeKind.Float32) => SharedType.Float32,
                _ => SharedType.Text(numbers[0])
            };
            Assert.Equal(value, SharedValue.Read(shared, value).Text);
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", shared));

            var outcome = await CopyAsync(new FakeTransferSource(table, [["7", null], ["8", value], ["9", null]]), Spec("refused"));

            var review = await ReviewAsync(table, Spec("refused"));
            Assert.Equal(type, review.Columns[1].TargetType);
            Assert.NotNull(review.Columns[1].StopsIf);
            var error = Assert.IsType<TransferValueException>(outcome.Error);
            Assert.Equal($"Row 2, column v: {problem}.", error.Message);
            Assert.Equal($"The row with id = 8, column v: {problem}. The value is \"{value}\".", error.MessageWithValue);
        }

        // Any number comes back as the same one: SQL Server doesn't read every text as the nearest number (SqlServerEditValue).
        [Fact]
        public async Task Numbers_at_random_come_back_as_they_were()
        {
            var random = new Random(211);
            var rows = Enumerable.Range(1, 20_000).Select(id =>
            {
                double d;
                float f;
                do { d = BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue)); } while (!double.IsNormal(d));
                do { f = BitConverter.Int32BitsToSingle(random.Next(int.MinValue, int.MaxValue)); } while (!float.IsNormal(f));
                var ticks = random.NextInt64(DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay) + TimeSpan.TicksPerDay / 2;
                return new string?[] { SharedValue.FromInteger(id), SharedValue.FromDouble(d), SharedValue.FromSingle(f), SharedValue.FromDouble(random.Next(-100_000, 100_000) / 100.0),
                    SharedValue.FromDateTime(new DateTime(ticks)), SharedValue.FromInstant(new DateTimeOffset(ticks, TimeSpan.FromMinutes(random.Next(-600, 600)))) };
            }).ToArray();
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("d", SharedType.Float64), Column("f", SharedType.Float32), Column("s", SharedType.Float64),
                Column("t", SharedType.DateTime(7)), Column("i", SharedType.Instant(7)));

            Assert.Equal(rows.Length, (await CopyAsync(new FakeTransferSource(table, rows), Spec("numbers"))).Completed.RowsCopied);
            Assert.Equal(rows, await StoredAsync("dbo.numbers"));
        }

        // ---- An existing table ----

        [Fact]
        public async Task Rows_are_added_to_columns_of_other_types()
        {
            await RunAsync("""
                CREATE TABLE dbo.target (ID int NOT NULL PRIMARY KEY, bo int, i2 tinyint, i4 bit, i8 decimal(20,1), d5 money, d38 bigint, f8 decimal(10,3), f4 float,
                    te varchar(40) COLLATE Cyrillic_General_CI_AS, t5 nchar(8), xm xml, da datetime, dt smalldatetime, ti time(3), ins datetimeoffset(2), uu varchar(36), js ntext, tn int, tg uniqueidentifier, by1 binary(2),
                    added int NOT NULL DEFAULT (42), twice AS ID * 2, rv rowversion);
                INSERT dbo.target (ID) VALUES (-1);
                """);
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("bo", SharedType.Boolean), Column("i2", SharedType.Int16), Column("i4", SharedType.Int32), Column("i8", SharedType.Int64),
                Column("d5", SharedType.Decimal(5, 2)), Column("d38", SharedType.Decimal(38, 5)), Column("f8", SharedType.Float64), Column("f4", SharedType.Float32), Column("te", SharedType.Text()), Column("t5", SharedType.Text(5)),
                Column("xm", SharedType.Text()), Column("da", SharedType.Date), Column("dt", SharedType.DateTime(6)), Column("ti", SharedType.Time(6)), Column("ins", SharedType.Instant(6)), Column("uu", SharedType.Uuid),
                Column("js", SharedType.Json), Column("tn", SharedType.Text()), Column("tg", SharedType.Text(36)), Column("by1", SharedType.Binary()), Column("only here", SharedType.Int32), Column("TWICE", SharedType.Int32), Column("rv", SharedType.Binary()));
            var source = new FakeTransferSource(table,
                ["1", "true", "255", "1", "9223372036854775807", "999.99", "9223372036854775807", "1E+06", "0.1", "привет  ", "ab", "<a>\n <b/> </a>", "1753-01-01", "2026-12-23 13:45:00", "13:45:07.123",
                    "2026-12-23 13:45:07.12+02:00", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "{ \"ж\": 1 }", "-5", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "0A00", "1", "2", "FF"],
                ["2", .. new string?[23]]);

            var outcome = await CopyAsync(source, Spec("target", TableCopyMode.Append));

            Assert.Equal(2, outcome.Completed.RowsCopied);
            Assert.Equal(["only here"], outcome.Completed.SkippedColumns);
            Assert.Equal(["only here"], outcome.Started!.SkippedColumns);
            Assert.Contains("Column TWICE: Not copied: SQL Server fills the target's column itself.", outcome.Completed.Notes);
            Assert.Contains("Column rv: Not copied: SQL Server fills the target's column itself.", outcome.Completed.Notes);
            // Values that aren't written aren't read either.
            Assert.DoesNotContain(source.Asked!, column => column.Name is "only here" or "TWICE" or "rv");
            var rows = await StoredAsync("(SELECT ID, bo, i2, i4, i8, d5, d38, f8, f4, te, t5, CONVERT(nvarchar(max), xm, 1) AS xm, da, dt, ti, ins, uu, js, tn, tg, by1, added, twice FROM dbo.target) AS t");
            Assert.Equal((string?[])["1", "1", "255", "true", "9223372036854775807", "999.99", "9223372036854775807", "1000000", "0.1", "привет  ", "ab      ", "<a>\n <b/> </a>", "1753-01-01 00:00:00", "2026-12-23 13:45:00", "13:45:07.123",
                "2026-12-23 13:45:07.12+02:00", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "{ \"ж\": 1 }", "-5", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "0A00", "42", "2"], rows[1]);
            Assert.Equal((string?[])["2", .. new string?[20], "42", "4"], rows[2]);
        }

        // PostgreSQL's timestamptz into a datetime2 that is there already, and the same into SQL Server's older types. The login's
        // language is French, and the times with +02:00 and -14:00 are the first and the last that their column takes.
        [Fact]
        public async Task An_instant_is_stored_in_UTC_where_the_column_keeps_no_offset()
        {
            await RunAsync("CREATE TABLE dbo.target (id int, d2 datetime2(7), dt datetime, sd smalldatetime, dto datetimeoffset(7), tx nvarchar(40));");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("d2", SharedType.Instant(7)), Column("dt", SharedType.Instant(3)), Column("sd", SharedType.Instant(0)), Column("dto", SharedType.Instant(7)), Column("tx", SharedType.Instant(7)));
            const string usual = "2026-02-01 00:30:00+02:00";

            var outcome = await CopyAsync(new FakeTransferSource(table,
                ["1", "2026-02-01 00:30:00.1234567+02:00", "2026-02-01 00:30:00.123+02:00", usual, "2026-02-01 00:30:00.1234567+02:00", usual],
                ["2", "0001-01-01 14:00:00+14:00", "1753-01-01 02:00:00+02:00", "1900-01-01 02:00:00+02:00", "0001-01-01 14:00:00+14:00", usual],
                ["3", "9999-12-31 09:59:59.9999999-14:00", "9999-12-31 09:59:59.997-14:00", "2079-06-06 09:59:00-14:00", "9999-12-31 09:59:59.9999999-14:00", usual],
                ["4", null, null, null, null, null]), Spec("target", TableCopyMode.Append));

            Assert.Equal(4, outcome.Completed.RowsCopied);
            Assert.Equal((IEnumerable<string?[]>)[
                ["1", "2026-01-31 22:30:00.1234567", "2026-01-31 22:30:00.123", "2026-01-31 22:30:00", "2026-02-01 00:30:00.1234567+02:00", usual],
                ["2", "0001-01-01 00:00:00", "1753-01-01 00:00:00", "1900-01-01 00:00:00", "0001-01-01 14:00:00+14:00", usual],
                ["3", "9999-12-31 23:59:59.9999999", "9999-12-31 23:59:59.997", "2079-06-06 23:59:00", "9999-12-31 09:59:59.9999999-14:00", usual],
                ["4", null, null, null, null, null]], await StoredAsync("dbo.target"));

            const string inUtc = "The target's column keeps no offset: the times are stored in UTC.";
            var review = await ReviewAsync(table, Spec("target", TableCopyMode.Append));
            Assert.Null(review.Blocker);
            Assert.All(review.Columns.Skip(1).Take(3), column => Assert.Equal(new TransferRemark(TransferRemarkWeight.Loss, inUtc), Assert.Single(column.Remarks)));
            Assert.Empty(review.Columns[4].Remarks);
            Assert.Contains($"Column d2: {inUtc}", outcome.Completed.Notes);
            // A new table keeps the offset.
            Assert.Equal("datetimeoffset(7)", (await ReviewAsync(table, Spec("new"))).Columns[1].TargetType);
        }

        public static TheoryData<string, string, string, string> RefusedByAnExistingColumn => new()
        {
            { "Int64", "smallint", "32768", "smallint takes a whole number from -32768 to 32767" },
            { "Int64", "bit", "2", "bit takes true or false, yes or no, on or off, 1 or 0" },
            { "Int64", "float", "9007199254740993", "float keeps about 15 digits and would change the value; write fewer digits" },
            { "Decimal", "int", "1.5", "int takes a whole number from -2147483648 to 2147483647" },
            { "Decimal", "smallmoney", "214748.3648", "smallmoney takes numbers from -214748.3648 to 214748.3647" },
            { "Float64", "bigint", "NaN", "bigint takes a whole number from -9223372036854775808 to 9223372036854775807" },
            { "Float64", "real", "0.123456789", "real keeps about 7 digits and would change the value; write fewer digits" },
            { "Float64", "decimal(10,2)", "1E-05", "decimal(10,2) keeps 2 decimal places, and the value has more" },
            { "DateTime", "datetime", "2026-12-23 13:45:07.001", "datetime keeps time in steps of .000, .003 and .007 seconds" },
            { "DateTime", "datetime", "1752-12-31 00:00:00", "datetime takes dates from 1753-01-01 to 9999-12-31" },
            { "DateTime", "smalldatetime", "2026-12-23 13:45:07", "smalldatetime keeps no seconds" },
            { "Instant", "datetime2(3)", "2026-12-23 13:45:07.1234+02:00", "datetime2(3) keeps 3 digits of a second's fraction, and the value has more" },
            { "Instant", "datetime", "2026-12-23 13:45:07.001+02:00", "datetime keeps time in steps of .000, .003 and .007 seconds" },
            { "Instant", "datetime", "1753-01-01 01:59:59+02:00", "datetime takes dates from 1753-01-01 to 9999-12-31" },
            { "Instant", "smalldatetime", "2026-12-23 13:45:07+02:00", "smalldatetime keeps no seconds" },
            { "Instant", "smalldatetime", "2079-06-06 10:00:00-14:00", "smalldatetime takes dates from 1900-01-01 to 2079-06-06" },
            { "Instant", "datetimeoffset(0)", "2026-12-23 13:45:07.5+00:00", "datetimeoffset(0) keeps no digits of a second's fraction, and the value has more" },
            { "Text", "nvarchar(3)", "abcd", "it has 4 characters, more than nvarchar(3) has room for" },
            { "Text", "varchar(20)", "ж", "some of its characters don't exist in the column's character set (collation Polish_CI_AS)" },
            { "Text", "varchar(3) COLLATE Latin1_General_100_CI_AS_SC_UTF8", "жж", "it has 4 bytes, more than varchar(3) has room for" },
            { "Text", "xml", "<a>", "SQL Server can't read it as XML (it must be well-formed, without a DTD, and its declaration can't name an encoding like utf-8)" },
            { "Text", "int", "007", "the text isn't written exactly as a value of the target's type int is" },
            { "Text", "date", "23.12.2026", "the text isn't written exactly as a value of the target's type date is" },
            { "Binary", "varbinary(2)", "0A0B0C", "varbinary(2) takes at most 2 bytes, and the value has 3" },
            { "Binary", "binary(2)", "0A", "binary(2) takes exactly 2 bytes, and the value has 1" }
        };

        [Theory]
        [MemberData(nameof(RefusedByAnExistingColumn))]
        public async Task A_value_that_an_existing_column_cannot_hold_stops_the_copy(string kind, string target, string value, string problem)
        {
            await RunAsync($"CREATE TABLE dbo.target (id int, v {target} NULL); INSERT dbo.target VALUES (0, NULL);");
            var type = kind switch
            {
                "Int64" => SharedType.Int64, "Decimal" => SharedType.Decimal(), "Float64" => SharedType.Float64, "DateTime" => SharedType.DateTime(6), "Instant" => SharedType.Instant(6),
                "Binary" => SharedType.Binary(), _ => SharedType.Text()
            };
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", type));

            // Not the last row, so what only the server sees is found after its row is gone.
            var outcome = await CopyAsync(new FakeTransferSource(table, [["1", null], ["2", value], ["3", null]]), Spec("target", TableCopyMode.Append));

            Assert.NotNull((await ReviewAsync(table, Spec("target", TableCopyMode.Append))).Columns[1].StopsIf);
            var error = Assert.IsType<TransferValueException>(outcome.Error);
            Assert.Equal($"Row 2, column v: {problem}.", error.Message);
            Assert.EndsWith($", column v: {problem}. The value is \"{value}\".", error.MessageWithValue);
        }

        [Fact]
        public async Task A_NULL_for_a_column_that_takes_none_stops_the_copy()
        {
            await RunAsync("CREATE TABLE dbo.target (id int NOT NULL, v int NOT NULL DEFAULT (1));");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", SharedType.Int32));

            Assert.Equal("a value is NULL", (await ReviewAsync(table, Spec("target", TableCopyMode.Append))).Columns[1].StopsIf);
            Assert.Equal("The row with id = 2, column v: the target's column takes no NULL.",
                (await CopyAsync(new FakeTransferSource(table, [["1", "1"], ["2", null]]), Spec("target", TableCopyMode.Append))).Refusal);
        }

        [Fact]
        public async Task What_speaks_against_an_existing_table_is_in_the_review()
        {
            await RunAsync("CREATE TABLE dbo.target (id int NOT NULL, needed int NOT NULL, bytes varbinary(10));\nGO\nCREATE VIEW dbo.a_view AS SELECT id FROM dbo.target;\nGO\n"
                + "CREATE TABLE dbo.decided (id int);\nGO\nCREATE TRIGGER dbo.instead ON dbo.decided INSTEAD OF INSERT AS RETURN;");
            var append = Spec("target", TableCopyMode.Append);

            var review = await ReviewAsync(Table(Column("id", SharedType.Int32), Column("bytes", SharedType.Text())), append);
            Assert.Null(review.CreateTable);
            Assert.Equal("Column needed of the target takes no NULL and has no default, and no column of the source goes into it.", review.Blocker);
            Assert.Equal(new TransferRemark(TransferRemarkWeight.Blocks, "Its values can't go into the target's column, which is varbinary(10)."), Assert.Single(review.Columns[1].Remarks));
            Assert.Equal(review.Blocker, (await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int32)), [["1"]]), append)).Refusal);

            Assert.StartsWith("The target has a trigger that runs instead of an INSERT", (await ReviewAsync(Table(Column("id", SharedType.Int32)), Spec("decided", TableCopyMode.Append))).Blocker);
            Assert.Equal("No column of the table can be copied.", (await ReviewAsync(Table(Column("other", SharedType.Int32)), Spec("neighbour", TableCopyMode.Append))).Blocker);
            foreach (var name in new[] { "nothing", "a_view" })
            {
                Assert.Equal($"Table dbo.{name} was not found.", (await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ReviewAsync(Table(Column("id", SharedType.Int32)), Spec(name, TableCopyMode.Append)))).Message);
                Assert.IsType<DatabaseObjectNotFoundException>((await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int32)), [["1"]]), Spec(name, TableCopyMode.Append))).Error);
            }
        }

        [Fact]
        public async Task Numbers_for_an_identity_column_are_kept_and_the_next_number_moves_past_them()
        {
            await RunAsync("CREATE TABLE dbo.target (id int IDENTITY(5,5) PRIMARY KEY, v nvarchar(10)); INSERT dbo.target VALUES (N'a');");

            Assert.Equal(2, (await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int64), Column("v", SharedType.Text())), [["100", "b"], ["-3", "c"]]), Spec("target", TableCopyMode.Append))).Completed.RowsCopied);

            await RunAsync("INSERT dbo.target VALUES (N'd');");
            Assert.Equal(["-3|c", "5|a", "100|b", "105|d"], await RowsAsync("SELECT id, v FROM dbo.target ORDER BY id"));
        }

        [Fact]
        public async Task A_rule_of_the_table_that_one_row_breaks_undoes_all()
        {
            await RunAsync("CREATE TABLE dbo.target (id int PRIMARY KEY, v int CHECK (v > 0), n int REFERENCES dbo.neighbour (id)); INSERT dbo.target VALUES (1, 1, 1);"
                + "CREATE TABLE dbo.ignoring (id int PRIMARY KEY WITH (IGNORE_DUP_KEY = ON)); INSERT dbo.ignoring VALUES (1);");
            var table = Table(Column("id", SharedType.Int32), Column("v", SharedType.Int32), Column("n", SharedType.Int32));
            async Task<int> ErrorAsync(params string?[] row) => (await CopyAsync(new FakeTransferSource(table, [["7", "1", "1"], row]), Spec("target", TableCopyMode.Append))).ServerError;

            // A CHECK, a foreign key, the primary key.
            Assert.Equal(547, await ErrorAsync("8", "0", "1"));
            Assert.Equal(547, await ErrorAsync("8", "1", "99"));
            Assert.Equal(2627, await ErrorAsync("1", "1", "1"));
            Assert.Equal("The table did not take 1 of the 2 rows: one of its indexes leaves out duplicates (IGNORE_DUP_KEY).",
                (await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int32)), [["1"], ["2"]]), Spec("ignoring", TableCopyMode.Append))).Refusal);
        }

        // ---- Triggers ----

        private static readonly SharedTable OneNumber = Table(Column("id", SharedType.Int32));

        [Theory]
        [InlineData("UPDATE dbo.target SET id = id * 10", null)]
        [InlineData("ROLLBACK", "3609")]
        [InlineData("ROLLBACK; WHILE @@TRANCOUNT < 40 BEGIN TRANSACTION", "A trigger of dbo.target rolled the copy back.")]
        [InlineData("COMMIT", null)]
        [InlineData("WHILE @@TRANCOUNT > 0 COMMIT", "saved")]
        public async Task A_trigger_of_the_table_runs_and_is_guarded_against(string body, string? expected)
        {
            await RunAsync($"CREATE TABLE dbo.target (id int);\nGO\nCREATE TRIGGER dbo.after_insert ON dbo.target AFTER INSERT AS {body};");
            var spec = Spec("target", TableCopyMode.Append);

            Assert.Equal(["The target has triggers. Those for new rows run, and may change or remove the copied rows or add others."], (await ReviewAsync(OneNumber, spec)).Notes());
            var outcome = await CopyAsync(new FakeTransferSource(OneNumber, [["1"], ["2"]]), spec);

            if (expected is null)
            {
                Assert.Equal(2, outcome.Completed.RowsCopied);
                Assert.Equal(body.StartsWith("UPDATE", StringComparison.Ordinal) ? ["10", "20"] : ["1", "2"], await RowsAsync("SELECT id FROM dbo.target ORDER BY id"));
            }
            else if (expected == "saved")
            {
                Assert.Equal("A trigger of dbo.target may have saved the rows before the copy was checked, so it isn't known whether they are there. Look at dbo.target before you copy again: either all 2 rows were added, or none.",
                    Assert.IsType<ChangesKeptException>(outcome.Error).Message);
            }
            else if (int.TryParse(expected, out var number))
            {
                Assert.Equal(number, outcome.ServerError);
            }
            else
            {
                Assert.Equal(expected, outcome.Refusal);
            }
        }

        // Without rows and without an error: only the look at the transaction shows it.
        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        public async Task A_trigger_of_the_database_that_undoes_the_new_table_is_noticed(int rows)
        {
            await RunAsync("CREATE TRIGGER undo_it ON DATABASE FOR CREATE_TABLE AS BEGIN ROLLBACK; WHILE @@TRANCOUNT < 40 BEGIN TRANSACTION; END;");

            Assert.Equal("A trigger of the database rolled the copy back.",
                (await CopyAsync(new FakeTransferSource(OneNumber, [.. Enumerable.Range(1, rows).Select(i => new[] { $"{i}" })]), Spec("made"))).Refusal);
        }

        [Fact]
        public async Task A_trigger_of_the_database_that_commits_the_new_table_gets_no_promise()
        {
            await RunAsync("CREATE TRIGGER commit_it ON DATABASE FOR CREATE_TABLE AS BEGIN WHILE @@TRANCOUNT > 0 COMMIT; END;");

            var outcome = await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("made"));

            Assert.StartsWith("A trigger of the database may have saved the new table before the copy was checked", Assert.IsType<ChangesKeptException>(outcome.Error).Message);
        }

        // ---- While it runs ----

        private static async IAsyncEnumerable<string?[]> NumbersAsync(int count, Func<int, Task>? before = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var i = 1; i <= count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await (before?.Invoke(i) ?? Task.CompletedTask);
                yield return [SharedValue.FromInteger(i)];
            }
        }

        [Fact]
        public async Task The_table_is_neither_there_nor_locked_before_the_last_row_is()
        {
            await RunAsync("CREATE TABLE dbo.target (id int); INSERT dbo.target VALUES (0);");
            var source = new FakeTransferSource(OneNumber, NumbersAsync(20_000, async i =>
            {
                if (i == 20_000)
                {
                    await RunAsync("SET LOCK_TIMEOUT 0; INSERT dbo.target VALUES (-1); DELETE dbo.target WHERE id = -1;");
                    await Task.Delay(600);
                }
            }));

            var outcome = await CopyAsync(source, Spec("target", TableCopyMode.Append));

            Assert.Equal(20_000, outcome.Completed.RowsCopied);
            Assert.Contains(outcome.Progress, rows => rows == 19_999);
        }

        [Fact]
        public async Task An_error_of_the_source_is_passed_on_as_it_is()
        {
            foreach (var error in new Exception[] { new InvalidScriptException("The connection to the source server broke during the copy."), new InvalidOperationException("Something else."), new TransferValueException(OneNumber, OneNumber.Columns, ["x"], 7000, 0, "it isn't a whole number") })
            {
                Assert.Same(error, (await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(10_000, i => i == 7000 ? throw error : Task.CompletedTask)), Spec("made"))).Error);
            }
        }

        [Fact]
        public async Task Stop_while_the_source_is_read()
        {
            using var stop = new CancellationTokenSource();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(int.MaxValue, i =>
            {
                if (i == 12_000)
                {
                    stop.Cancel();
                }
                return Task.CompletedTask;
            }));

            Assert.IsAssignableFrom<OperationCanceledException>((await CopyAsync(source, Spec("made"), ct: stop.Token)).Error);
            Assert.InRange(source.Given, 12_000, 12_001);
        }

        // Another session holds the table: the copy waits for as long as it takes, and Stop ends it.
        [Fact]
        public async Task Stop_while_the_target_is_locked()
        {
            await RunAsync("CREATE TABLE dbo.target (id int);");
            await using var other = Connection(_database);
            await other.OpenAsync();
            await using var transaction = (SqlTransaction)await other.BeginTransactionAsync();
            await new SqlCommand("INSERT dbo.target WITH (TABLOCKX) VALUES (1)", other, transaction).ExecuteNonQueryAsync();
            using var stop = new CancellationTokenSource();
            await using var client = await ConnectAsync();
            var source = new FakeTransferSource(OneNumber, [["1"], ["2"]]);

            var copy = client.TransferWriter.Write(source, Spec("target", TableCopyMode.Append), _ => Task.CompletedTask, _ => Task.CompletedTask, stop.Token);
            await Task.Delay(1500);
            Assert.False(copy.IsCompleted);
            Assert.False(source.IsReading);
            var clock = Stopwatch.StartNew();
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy);

            Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
            await transaction.RollbackAsync();
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM dbo.target"));
        }

        [Fact]
        public async Task Stop_while_the_rows_are_written()
        {
            using var stop = new CancellationTokenSource();
            // The trigger keeps the INSERT busy after the last row.
            await RunAsync("CREATE TABLE dbo.target (id int);\nGO\nCREATE TRIGGER dbo.slow ON dbo.target AFTER INSERT AS WAITFOR DELAY '00:01:00';");
            var clock = Stopwatch.StartNew();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(100, i =>
            {
                if (i == 100)
                {
                    stop.CancelAfter(1000);
                }
                return Task.CompletedTask;
            }));

            Assert.IsAssignableFrom<OperationCanceledException>((await CopyAsync(source, Spec("target", TableCopyMode.Append), ct: stop.Token)).Error);
            // The stop's timer may be a few milliseconds early.
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(15));
        }

        [Fact]
        public async Task An_error_of_the_caller_ends_the_copy()
        {
            await using var client = await ConnectAsync();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(int.MaxValue, i => i % 1000 == 0 ? Task.Delay(1) : Task.CompletedTask));

            var error = await Assert.ThrowsAsync<IOException>(() => client.TransferWriter.Write(source, Spec("made"), _ => Task.CompletedTask, _ => throw new IOException("gone")));

            Assert.Equal("gone", error.Message);
            Assert.False(source.IsReading);
            Assert.Equal("<null>", await ScalarAsync("SELECT OBJECT_ID('dbo.made')"));
        }

        // The caller's error comes when the rows are there already: "failed" would be wrong.
        [Fact]
        public async Task An_error_of_the_caller_after_the_rows_are_saved_does_not_hide_them()
        {
            await using var client = await ConnectAsync();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(2, i => i == 2 ? Task.Delay(600) : Task.CompletedTask));

            var result = await client.TransferWriter.Write(source, Spec("made"), _ => Task.CompletedTask, async _ =>
            {
                for (var i = 0; i < 100 && await ScalarAsync("SELECT OBJECT_ID('dbo.made')") == "<null>"; i++)
                {
                    await Task.Delay(100);
                }
                throw new IOException("gone");
            });

            Assert.Equal(2, result.RowsCopied);
            Assert.Equal("2", await ScalarAsync("SELECT COUNT(*) FROM dbo.made"));
        }

        // A Stop between the last row and the transaction: no trigger can have run, so nothing is unknown.
        [Fact]
        public async Task Stop_before_the_transaction_begins_is_only_a_stop()
        {
            await RunAsync("CREATE TABLE dbo.target (id int);\nGO\nCREATE TRIGGER dbo.after_insert ON dbo.target AFTER INSERT AS RETURN;");
            await using var client = await ConnectAsync();
            var plan = SqlServerTransferSql.Append(OneNumber, await SqlServerTableEditor.ReadTableAsync(client.Connection, "dbo", "target", CancellationToken.None), new Dictionary<string, string>());
            Assert.True(plan.Target.HasTriggers);
            var staged = new SqlServerStagedRows(client.Connection, plan.Target, -1, message => new InvalidScriptException(message));
            Assert.Equal(1, await staged.StageAsync(NumbersAsync(1), (_, _, problem, _) => new InvalidScriptException(problem), null, CancellationToken.None));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => staged.WriteAsync(1, new CancellationToken(canceled: true)));
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM dbo.target"));
        }

        [Fact]
        public async Task A_connection_that_breaks_says_which_one()
        {
            var ids = new List<int>();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(30_000, async i =>
            {
                if (i == 12_000)
                {
                    await RunAsync($"KILL {ids[0]}");
                }
            }));

            var outcome = await CopyAsync(source, Spec("made"), connected: client => ids.Add((int)new SqlCommand("SELECT CAST(@@SPID AS int)", client.Connection).ExecuteScalar()!));

            Assert.StartsWith("The connection to the target server broke during the copy. ", outcome.Refusal);
        }

        [Fact]
        public async Task Without_the_right_to_write_nothing_happens()
        {
            await RunAsync($"CREATE TABLE dbo.target (id int);\nGO\nALTER ROLE db_owner DROP MEMBER {_login}; GRANT SELECT TO {_login};");

            Assert.Equal(262, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("made"))).ServerError);
            Assert.Equal(229, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("target", TableCopyMode.Append))).ServerError);
        }

        // The server is there and says nothing: the user's Stop must not wait for it, and the source's connection must be free.
        [Fact]
        public async Task Stop_while_the_server_does_not_answer()
        {
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            using var stop = new CancellationTokenSource();
            var clock = new Stopwatch();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(100_000, i =>
            {
                if (i == 12_000)
                {
                    proxy.Stall();
                    clock.Start();
                    stop.CancelAfter(1000);
                }
                return Task.CompletedTask;
            }));
            await using var client = await ConnectAsync(port: proxy.Port);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TransferWriter.Write(source, Spec("made"), _ => Task.CompletedTask, _ => Task.CompletedTask, stop.Token));

            // The stop's timer may be a few milliseconds early.
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(8));
            Assert.False(source.IsReading);
            Assert.InRange(source.Given, 12_000, 20_000);
        }

        [Theory]
        [InlineData(TableCopyMode.Create, false)]
        [InlineData(TableCopyMode.Create, true)]
        [InlineData(TableCopyMode.Append, false)]
        [InlineData(TableCopyMode.Append, true)]
        public async Task A_connection_that_breaks_at_any_moment_leaves_all_rows_or_none_and_the_answer_is_true(TableCopyMode mode, bool deliver)
        {
            var (unknown, failed) = (0, 0);
            for (var (moment, tries) = (1, 0); tries < 100; moment++, tries++)
            {
                await RunAsync($"DROP TABLE IF EXISTS dbo.broken; {(mode == TableCopyMode.Append ? "CREATE TABLE dbo.broken (id int);" : "")}");
                await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
                await using var client = await ConnectAsync(port: proxy.Port);
                proxy.Arm(moment, deliver);

                var error = await Record.ExceptionAsync(() => client.TransferWriter.Write(new FakeTransferSource(Table(Column("id", SharedType.Int32, key: 1)), NumbersAsync(100)), Spec("broken", mode), _ => Task.CompletedTask, _ => Task.CompletedTask));

                // Counts the rows, and so waits until the server has noticed the break and rolled back or committed. The count in
                // sys.partitions doesn't wait: it has the rows of a transaction that is still open.
                var rows = await ScalarAsync("IF OBJECT_ID('dbo.broken') IS NULL SELECT NULL ELSE EXEC ('SELECT COUNT(*) FROM dbo.broken')");
                var nothing = mode == TableCopyMode.Create ? "<null>" : "0";
                if (!proxy.HasBroken)
                {
                    Assert.Null(error);
                    Assert.Equal("100", rows);
                    if (unknown > 0)
                    {
                        break;
                    }
                    // The number of messages differs by one or two between copies, so the commit may have been missed.
                    moment -= 4;
                }
                else if (error is ChangesKeptException)
                {
                    unknown++;
                    Assert.Equal("The connection to SQL Server broke while the rows were being saved, so it isn't known whether they are there. Look at dbo.broken before you copy again: "
                        + (mode == TableCopyMode.Create ? "if the table is there, it is complete." : "either all 100 rows were added, or none."), error.Message);
                    Assert.Equal(deliver ? "100" : nothing, rows);
                }
                else if (error is not null)
                {
                    failed++;
                    Assert.StartsWith("The connection to the target server broke during the copy. ", Assert.IsType<InvalidScriptException>(error).Message);
                    Assert.DoesNotContain("destination table", error.Message);
                    // What the command after a break says that nobody noticed.
                    Assert.DoesNotContain("requires an open", error.Message);
                    Assert.Equal(nothing, rows);
                }
                else
                {
                    // The last goodbye broke.
                    Assert.Equal("100", rows);
                }
            }
            Assert.True(unknown > 0 && failed > 5, $"{unknown} unknown, {failed} failed");
        }

        // The temporary tables, the lock timeout and IDENTITY_INSERT are the connection's, so it must not be used again.
        [Fact]
        public async Task The_connection_does_not_go_back_to_the_pool()
        {
            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("made"))).Completed.RowsCopied);

            var count = "";
            for (var i = 0; i < 50 && count != "0"; i++)
            {
                await Task.Delay(100);
                count = await ScalarAsync($"SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE login_name = N'{_login}'");
            }
            Assert.Equal("0", count);
        }
    }
}
