using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.Providers.MySql;
using MySqlConnector;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using static MDBNavigator.API.Tests.Infrastructure.MySqlCopyServer;

namespace MDBNavigator.API.Tests
{
    // MySQL's and MariaDB's writing half of a copy between database types, directly against real servers, with rows from a source of
    // the test's own (FakeTransferSource). Each test has a database of its own. Every copy goes through CopyAsync, which looks at the
    // whole database before and after: a copy that fails leaves nothing, and none changes another table.
    public abstract class MySqlTransferWriterTests : IAsyncLifetime
    {
        // So that a copy that never ends fails its test instead of holding all the others.
        private static readonly TimeSpan TooLong = TimeSpan.FromSeconds(60);

        private readonly MySqlCopyServer _server;
        private readonly string _database = $"write_{Guid.NewGuid():N}";
        private readonly string _login = $"w_{Guid.NewGuid():N}"[..30];

        protected MySqlTransferWriterTests(MySqlServerFixture fixture) => _server = new MySqlCopyServer(fixture.Host, fixture.Port, fixture.IsMariaDb);

        private bool IsMariaDb => _server.IsMariaDb;
        // As the messages name it.
        private string Product => IsMariaDb ? "MariaDB" : "MySQL";

        // Another character set than the server's: a new table has to bring its own.
        public Task InitializeAsync() => _server.ExecAsync("", $"CREATE DATABASE {_database} CHARACTER SET latin1; "
            + $"CREATE TABLE {_database}.neighbour (id int PRIMARY KEY, v varchar(10)); INSERT {_database}.neighbour VALUES (1, 'a'), (2, NULL)");

        public Task DisposeAsync() => _server.ExecAsync("", $"DROP DATABASE {_database}; DROP USER IF EXISTS '{_login}'@'%'");

        // ---- Helpers ----

        private Task ExecAsync(string sql) => _server.ExecAsync(_database, sql);

        private Task<List<string>> RowsAsync(string sql) => _server.RowsAsync(_database, sql);

        private Task<IDatabaseClient> ConnectAsync(string? user = null, int? port = null)
            => _server.ConnectAsync(user is null ? new Place(_server, _database, "") { Port = port } : new Place(_server, _database, "") { User = user, Password = "Writer-1-writer", Port = port });

        // A table's rows in shared texts, as the reading half gives them.
        private async Task<List<string?[]>> StoredAsync(string table)
        {
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, table);
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(source.Table.Columns))
            {
                rows.Add(row);
            }
            return rows;
        }

        private static SharedColumn Column(string name, SharedType type, int? key = null, bool nullable = true, bool numbered = false)
            => new() { Name = name, Type = type, SourceType = "its type", IsNullable = nullable && key is null, KeyPosition = key, IsNumbered = numbered };

        private static SharedTable Table(params SharedColumn[] columns) => new() { Schema = "dbo", Name = "source", Columns = columns, EstimatedRows = 7 };

        private TableCopySpec Spec(string table, TableCopyMode mode = TableCopyMode.Create, string? schema = null) => new()
        {
            SourceSchema = "dbo", SourceTable = "source", TargetSchema = schema ?? _database, TargetTable = table, Mode = mode
        };

        private TableCopySpec Append => Spec("target", TableCopyMode.Append);

        private sealed record Outcome(TableCopyResult? Result, Exception? Error, IReadOnlyList<long> Progress, TableCopyStarted? Started)
        {
            public TableCopyResult Completed => Result ?? throw new Xunit.Sdk.XunitException($"The copy failed: {Error}");
            // The text for the user of a copy that was refused or failed.
            public string Refusal => Error switch
            {
                TransferValueException value => value.MessageWithValue,
                InvalidScriptException or DatabaseObjectNotFoundException => Error.Message,
                _ => throw new Xunit.Sdk.XunitException($"Not the expected kind of outcome: {Error?.ToString() ?? "completed"}")
            };
        }

        private async Task<Outcome> CopyAsync(ITableTransferSource source, TableCopySpec spec, CancellationToken ct = default, string? user = null)
        {
            var before = await _server.StateAsync(_database);
            var others = await _server.StateAsync(_database, spec.TargetTable);

            var progress = new List<long>();
            TableCopyStarted? startedWith = null;
            Outcome outcome;
            await using (var client = await ConnectAsync(user))
            {
                try
                {
                    var result = await client.TransferWriter.Write(source, spec, started =>
                    {
                        startedWith = started;
                        return Task.CompletedTask;
                    }, rows =>
                    {
                        progress.Add(rows);
                        return Task.CompletedTask;
                    }, ct).WaitAsync(TooLong);
                    outcome = new Outcome(result, null, progress, startedWith);
                }
                catch (Exception ex)
                {
                    outcome = new Outcome(null, ex, progress, startedWith);
                }
            }

            Assert.False(source is FakeTransferSource { IsReading: true }, "The writer still read from the source.");
            Assert.Equal(others, await _server.StateAsync(_database, spec.TargetTable));
            if (outcome.Error is not null and not ChangesKeptException)
            {
                // Whatever went wrong: nothing was written, and no table was made, also not under another name.
                Assert.Equal(before, await _server.StateAsync(_database));
            }
            return outcome;
        }

        private async Task<TransferReview> ReviewAsync(SharedTable table, TableCopySpec spec)
        {
            await using var client = await ConnectAsync();
            return await client.TransferWriter.Review(table, spec);
        }

        private async Task<long> CopiedAsync(SharedTable table, TableCopySpec spec, params string?[][] rows)
            => (await CopyAsync(new FakeTransferSource(table, rows), spec)).Completed.RowsCopied;

        private static readonly SharedTable OneNumber = Table(Column("id", SharedType.Int32));

        private static async IAsyncEnumerable<string?[]> NumbersAsync(int count, Func<int, Task>? before = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var i = 1; i <= count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await (before?.Invoke(i) ?? Task.CompletedTask);
                yield return [SharedValue.FromInteger(i)];
            }
        }

        // ---- A new table ----

        private static readonly SharedTable AllTypes = Table(
            Column("id", SharedType.Int32, key: 1), Column("bo", SharedType.Boolean), Column("i2", SharedType.Int16), Column("i4", SharedType.Int32), Column("i8", SharedType.Int64),
            Column("de", SharedType.Decimal()), Column("d5", SharedType.Decimal(5, 2)), Column("d65", SharedType.Decimal(65, 0)), Column("d30", SharedType.Decimal(30, 30)), Column("d1000", SharedType.Decimal(1000, 500)),
            Column("f4", SharedType.Float32), Column("f8", SharedType.Float64),
            Column("te", SharedType.Text()), Column("t0", SharedType.Text(0)), Column("t5", SharedType.Text(5)), Column("t4000", SharedType.Text(4000)), Column("t20000", SharedType.Text(20000)),
            Column("by", SharedType.Binary()), Column("b3", SharedType.Binary(3)),
            Column("da", SharedType.Date), Column("ti", SharedType.Time(6)), Column("t_0", SharedType.Time(0)), Column("dt", SharedType.DateTime(6)), Column("dt3", SharedType.DateTime(3)),
            Column("uu", SharedType.Uuid));

        private static readonly string Nines35 = new('9', 35);

        // The largest and the smallest, the empty values, the ones that are easily changed, NULLs.
        private static readonly string?[][] AllValues =
        [
            ["1", "true", "32767", "2147483647", "9223372036854775807",
                Nines35 + "." + new string('9', 30), "999.99", new string('9', 65), "0." + new string('9', 30), "-" + Nines35 + "." + new string('9', 30),
                "3.4028235E+38", "1.7976931348623157E+308",
                "a'b\\c \U0001F600 漢字 ж\t\r\n\u0001\u0000 end  ", "", "ab\U0001F600\U0001F600 ", new string('x', 4000), new string('漢', 20000),
                "00FF005C5C6E0A27", "0A0B00",
                "9999-12-31", "23:59:59.999999", "23:59:59", "9999-12-31 23:59:59.999999", "9999-12-31 23:59:59.999", "6f9619ff-8b86-d011-b42d-00c04fc964ff"],
            ["2", "false", "-32768", "-2147483648", "-9223372036854775808",
                "-0." + new string('0', 29) + "1", "-999.99", "-" + new string('9', 65), "-0." + new string('0', 29) + "1", "0",
                "-3.4028235E+38", "-1.7976931348623157E+308",
                "\\N", "", "     ", "\\.", "'); --",
                "", "",
                "0001-01-01", "00:00:00", "00:00:00", "0001-01-01 00:00:00", "0001-01-01 00:00:00.001", "00000000-0000-0000-0000-000000000000"],
            ["3", "true", "0", "0", "0", "0", "0", "0", "0", "0", "1E-45", "5E-324", "", "", "", "\\\\N\\t\\", "\"", "5C78", "",
                "2024-02-29", "00:00:00.000001", "12:00:00", "2026-01-02 03:04:05.1", "2026-01-02 03:04:05.12", "ffffffff-ffff-ffff-ffff-ffffffffffff"],
            ["4", "false", "-1", "-1", "-1", "0.0000000001", "0.1", "1", "0.1", "1.5", "0.1", "0.1", " ", "", " a", "a ", "%_", "FF", "FFFFFF",
                "1752-12-31", "01:02:03.04", "01:02:03", "1582-10-10 01:02:03", "1899-12-31 00:00:00", "01234567-89ab-cdef-8123-456789abcdef"],
            ["5", "false", "1", "1", "1", "1000", "100", "1000", "0.5", "1000", "16777216", "9007199254740993", "NULL", "", "01/02", "0x00", "a\u0301", "", "",
                "0999-12-31", "12:00:00", "12:00:00", "0101-02-03 00:00:00", "2026-02-01 00:00:00", "01234567-89ab-cdef-8123-456789abcdef"],
            // Longer than what is written into the statement itself.
            ["6", "false", "1", "1", "1", "1", "1", "1", "1", "1", "1", "1", new string('ж', 200_000) + "\\'", "", "", "", "", string.Concat(Enumerable.Repeat("00275C22FF", 40_000)), "",
                "2026-02-01", "12:00:00", "12:00:00", "2026-02-01 00:00:00", "2026-02-01 00:00:00", "01234567-89ab-cdef-8123-456789abcdef"],
            ["7", .. new string?[24]]
        ];

        // A shared text says it exactly, so the reading half's texts are compared; two types come back as another one.
        private static string? AsRead(string? value, SharedTypeKind kind) => kind == SharedTypeKind.Boolean ? value switch { "true" => "1", "false" => "0", _ => value }
            : kind == SharedTypeKind.Float64 && value == "9007199254740993" ? "9007199254740992" : value;

        // The server's own settings are the ones that would show if a value were changed by one of them.
        [Fact]
        public async Task Every_shared_type_arrives_as_it_was_in_a_new_table()
        {
            await using var mode = await _server.WithGlobalAsync("sql_mode", "ANSI_QUOTES,NO_BACKSLASH_ESCAPES,PIPES_AS_CONCAT" + (IsMariaDb ? ",EMPTY_STRING_IS_NULL" : ""));
            await using var zone = await _server.WithGlobalAsync("time_zone", "-03:30");
            var rows = AllValues.Select(row => row.Select((text, i) => text is null ? null : SharedValue.Read(AllTypes.Columns[i].Type, text).Text).ToArray()).ToArray();

            var outcome = await CopyAsync(new FakeTransferSource(AllTypes, rows), Spec("all_types"));

            Assert.Equal(AllValues.Length, outcome.Completed.RowsCopied);
            Assert.Equal(rows.Select(row => row.Select((text, i) => AsRead(text, AllTypes.Columns[i].Type.Kind))), await StoredAsync("all_types"));
            var types = (await ReviewAsync(AllTypes, Spec("other"))).Columns.Select(column => column.TargetType!).ToList();
            Assert.Equal(["int", "tinyint(1)", "smallint", "int", "bigint", "decimal(65,30)", "decimal(5,2)", "decimal(65,0)", "decimal(30,30)", "decimal(65,30)", "float", "double",
                "longtext", "varchar(1)", "varchar(5)", "varchar(4000)", "longtext", "longblob", "varbinary(3)", "date", "time(6)", "time", "datetime(6)", "datetime(3)", IsMariaDb ? "uuid" : "char(36)"], types);
            // The review names the types as the server does, but for the width of a number, which MariaDB still shows.
            Assert.Equal(types, (await RowsAsync("SELECT COLUMN_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'all_types' ORDER BY ORDINAL_POSITION"))
                .Select(type => type.StartsWith("tinyint", StringComparison.Ordinal) || !type.Contains("int(", StringComparison.Ordinal) ? type : type.Split('(')[0]));
            Assert.Equal("InnoDB|utf8mb4", await _server.TextAsync(_database, "SELECT ENGINE, LEFT(TABLE_COLLATION, 7) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'all_types'"));
        }

        // What a new table keeps in another way, which the review says: the moment without its offset, six digits of a second, cut and
        // not rounded (rounding would end at 24:00:00 and in the year 10000), JSON by its value, and on MariaDB no negative zero.
        [Fact]
        public async Task What_changes_in_a_new_table_is_what_the_review_says()
        {
            var table = Table(Column("ins", SharedType.Instant(7)), Column("ti", SharedType.Time(7)), Column("dt", SharedType.DateTime(7)), Column("js", SharedType.Json), Column("f4", SharedType.Float32), Column("f8", SharedType.Float64));

            var outcome = await CopyAsync(new FakeTransferSource(table,
                ["0001-01-01 14:00:00+14:00", "23:59:59.9999999", "9999-12-31 23:59:59.9999999", "{\"b\":1, \"a\":2, \"b\":[1.50 ,1E+2]}", "-0", "-0"],
                ["9999-12-31 09:59:59.9999999-14:00", "00:00:00.0000001", "0001-01-01 00:00:00.0000009", " null ", "0", "0"],
                ["2026-02-01 00:30:00.1234567+02:00", "12:00:00.1", "2026-02-01 12:00:00.1234567", "12345678901234567890123", "1", "1"]), Spec("changed"));

            var zero = IsMariaDb ? "0" : "-0";
            Assert.Equal((IEnumerable<string?[]>)[
                ["0001-01-01 00:00:00", "23:59:59.999999", "9999-12-31 23:59:59.999999", IsMariaDb ? "{\"b\":1, \"a\":2, \"b\":[1.50 ,1E+2]}" : "{\"a\": 2, \"b\": [1.5, 100.0]}", zero, zero],
                ["9999-12-31 23:59:59.999999", "00:00:00", "0001-01-01 00:00:00", IsMariaDb ? " null " : "null", "0", "0"],
                ["2026-01-31 22:30:00.123456", "12:00:00.1", "2026-02-01 12:00:00.123456", IsMariaDb ? "12345678901234567890123" : "1.2345678901234568e22", "1", "1"]], await StoredAsync("changed"));
            Assert.Equal((string[])[
                "Column ins: The target's column keeps no offset: the times are stored in UTC.",
                $"Column ins: {Product} keeps 6 digits of a second; a seventh is cut.",
                $"Column ti: {Product} keeps 6 digits of a second; a seventh is cut.",
                $"Column dt: {Product} keeps 6 digits of a second; a seventh is cut.",
                .. IsMariaDb
                    ? (string[])["Column js: JSON is stored as text, character by character.", "Column f4: A negative zero (-0) is stored as 0.", "Column f8: A negative zero (-0) is stored as 0."]
                    : ["Column js: JSON is kept by its value, not character by character: json drops blanks and the order of the names, and when a name comes twice it keeps the last one. "
                        + "It keeps a number as a whole number of 64 bits or as a double, so one with more than about 15 digits can change."],
                "Said by the rows."], outcome.Completed.Notes.Where(note => !note.StartsWith("The server takes at most", StringComparison.Ordinal)));
        }

        [Fact]
        public async Task The_reviews_statement_makes_the_same_table_as_the_copy()
        {
            var table = Table([.. AllTypes.Columns.Skip(1), Column("js", SharedType.Json), Column("line`\n--no", SharedType.Int64, key: 2), Column("Order Id", SharedType.Text(20), key: 1), Column("n", SharedType.Int32, nullable: false)]);

            Assert.Equal(1, await CopiedAsync(table, Spec("copied"), [.. AllValues[3].Skip(1), "1", "5", "x", "1"]));
            var statement = (await ReviewAsync(table, Spec("by_script"))).CreateTable!;
            await ExecAsync(statement);

            var made = await _server.DefinitionAsync(_database, "copied");
            Assert.Equal(made.Split('\n').Skip(1), (await _server.DefinitionAsync(_database, "by_script")).Split('\n').Skip(1));
            Assert.Contains("PRIMARY KEY (`Order Id`,`line``\n--no`)", made);
            Assert.EndsWith("    `n` int NOT NULL,\n    PRIMARY KEY (`Order Id`, `line``\n--no`)\n) ENGINE=InnoDB DEFAULT CHARACTER SET utf8mb4;", statement);
        }

        // A database in utf8mb4 gives a new table its own collation.
        [Fact]
        public async Task The_databases_own_collation_is_the_new_tables()
        {
            await ExecAsync($"ALTER DATABASE {_database} CHARACTER SET utf8mb4 COLLATE utf8mb4_bin");
            var table = Table(Column("k", SharedType.Text(5), key: 1));

            Assert.EndsWith("\n) ENGINE=InnoDB;", (await ReviewAsync(table, Spec("t"))).CreateTable);
            Assert.Equal(3, await CopiedAsync(table, Spec("t"), ["a"], ["A"], ["á"]));
            Assert.Equal("utf8mb4_bin", await _server.TextAsync(_database, "SELECT COLLATION_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 't'"));
        }

        [Fact]
        public async Task Names_are_kept_as_they_are()
        {
            var longest = new string('漢', 64);
            // As long as the name of a table's file can be.
            var longestTable = new string('漢', 49) + "abcdef";
            var table = Table(Column("id.x", SharedType.Int32, key: 1), Column("a`b", SharedType.Int32), Column(" c", SharedType.Int32), Column("select", SharedType.Int32), Column("x'y\\z\r\n@p ?", SharedType.Int32),
                Column("é", SharedType.Int32), Column("e", SharedType.Int32), Column("my_row_id", SharedType.Int32), Column(longest, SharedType.Int32));

            foreach (var name in new[] { "a.b]c 'd' \"e\" `f` \\ @x", longestTable })
            {
                Assert.Equal(1, await CopiedAsync(table, Spec(name), ["1", "2", "3", "4", "5", "6", "7", "8", "9"]));
                Assert.Equal(1, await CopiedAsync(table, Spec(name, TableCopyMode.Append), ["2", "2", "3", "4", "5", "6", "7", "8", "9"]));
                Assert.Equal((string?[])["1", "2", "3", "4", "5", "6", "7", "8", "9"], (await StoredAsync(name))[0]);
            }
        }

        [Fact]
        public async Task What_speaks_against_a_new_table_is_in_the_review_and_nothing_is_read()
        {
            await ExecAsync("CREATE VIEW a_view AS SELECT 1 AS x" + (IsMariaDb ? "; CREATE SEQUENCE a_sequence" : ""));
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

            foreach (var taken in IsMariaDb ? new[] { "neighbour", "a_view", "a_sequence" } : ["neighbour", "a_view"])
            {
                Assert.Equal($"Something named {taken} already exists in {_database}. Choose another name, or add the rows to it if it is a table.", await BlockerAsync(table, Spec(taken)));
            }
            Assert.Null((await ReviewAsync(table, Spec("NEIGHBOUR"))).Blocker);
            Assert.Equal("For MySQL and MariaDB the schema is the database: the two must be the same.", await BlockerAsync(table, Spec("t", schema: "mysql")));
            Assert.Equal($"The table name is longer than {Product}'s limit of 64 characters.", await BlockerAsync(table, Spec(new string('漢', 65))));
            foreach (var name in new[] { new string('漢', 51), new string('漢', 49) + "abcdefg", new string('-', 64) })
            {
                Assert.StartsWith("The table name is too long for the name of its file", await BlockerAsync(table, Spec(name)));
            }
            Assert.Equal($"The table name ends with a blank, which {Product} doesn't take in a name.", await BlockerAsync(table, Spec("t ")));
            Assert.Equal("The table name has a character that MySQL and MariaDB don't allow in names, such as an emoji.", await BlockerAsync(table, Spec("t\U0001F600")));
            Assert.Equal($"Column {new string('漢', 65)}: The column name is longer than {Product}'s limit of 64 characters.", await BlockerAsync(Table(Column(new string('漢', 65), SharedType.Int32)), Spec("t")));
            Assert.Equal($"Column a\t: The column name ends with a blank, which {Product} doesn't take in a name.", await BlockerAsync(Table(Column("a\t", SharedType.Int32)), Spec("t")));
            Assert.Equal("Column \U0001F600: The column name has a character that MySQL and MariaDB don't allow in names, such as an emoji.", await BlockerAsync(Table(Column("\U0001F600", SharedType.Int32)), Spec("t")));
            foreach (var name in new[] { "DB_ROW_ID", "db_trx_id", "DB_ROLL_PTR", "fts_doc_id" })
            {
                Assert.Equal($"Column {name}: InnoDB, which stores the table, has a column of this name itself, so no other can have it.", await BlockerAsync(Table(Column(name, SharedType.Int32)), Spec("t")));
                Assert.Equal(1166, (await Assert.ThrowsAsync<MySqlException>(() => ExecAsync($"CREATE TABLE t ({name} int)"))).Number);
            }
            Assert.Equal($"The column names Id and ID are the same name in {_database}.", await BlockerAsync(Table(Column("Id", SharedType.Int32), Column("ID", SharedType.Int32)), Spec("t")));
            Assert.Equal("No column of the table can be copied.", await BlockerAsync(Table(), Spec("t")));
            Assert.Equal($"A table can have at most 1,017 columns in {Product}, and this one has 1,018.",
                await BlockerAsync(Table([.. Enumerable.Range(0, 1018).Select(i => Column($"c{i}", SharedType.Boolean))]), Spec("t")));
        }

        // ---- The size of a row and of a key ----

        [Fact]
        public async Task A_table_as_wide_as_it_can_be()
        {
            var table = Table([.. Enumerable.Range(0, 1017).Select(i => Column($"c{i}", i == 0 ? SharedType.Int32 : SharedType.Boolean, key: i == 0 ? 1 : null))]);
            var rows = Enumerable.Range(1, 200).Select(row => Enumerable.Range(0, 1017).Select(i => i == 0 ? $"{row}" : i % 3 == 0 ? null : "true").ToArray()).ToArray();

            Assert.Equal(200, await CopiedAsync(table, Spec("wide"), rows));
            Assert.Equal(rows.Select(row => row.Select(value => value == "true" ? "1" : value)), await StoredAsync("wide"));
        }

        // What the app works out must be what the server says: with as many columns as the review allows the table can be made, with
        // one more it can't.
        [Theory]
        [InlineData("Text")]
        [InlineData("Text(10)")]
        [InlineData("Text(50)")]
        [InlineData("Text(300)")]
        [InlineData("Binary(20)")]
        [InlineData("Uuid")]
        [InlineData("Json")]
        [InlineData("Decimal")]
        [InlineData("DateTime(6)")]
        public async Task So_many_columns_of_a_type_and_no_more(string type)
        {
            foreach (var hasKey in new[] { false, true })
            {
                SharedTable Wide(int count) => Table([.. Enumerable.Range(0, count).Select(i => Column($"c{i}", hasKey && i == 0 ? SharedType.Int32 : TypeOf(type), key: hasKey && i == 0 ? 1 : null))]);
                var (fits, not) = (1, 1018);
                await using var client = await ConnectAsync();
                while (not - fits > 1)
                {
                    var middle = (fits + not) / 2;
                    if ((await client.TransferWriter.Review(Wide(middle), Spec("wide"))).Blocker is null) { fits = middle; } else { not = middle; }
                }
                await ExecAsync((await client.TransferWriter.Review(Wide(fits), Spec("wide"))).CreateTable! + " DROP TABLE wide;");
                Assert.Contains((await Assert.ThrowsAsync<MySqlException>(async () => await ExecAsync((await client.TransferWriter.Review(Wide(not), Spec("wide"))).CreateTable!))).Number, (int[])[1117, 1118]);
            }
        }

        // 65,535 bytes for a row: the longest columns become long texts, and no more of them than have to.
        [Fact]
        public async Task Columns_that_are_too_long_together_lose_their_limits()
        {
            var table = Table(Column("k", SharedType.Text(700), key: 1), Column("a", SharedType.Text(9000)), Column("b", SharedType.Text(6000)), Column("c", SharedType.Binary(30000)), Column("d", SharedType.Text(16383)), Column("e", SharedType.Text(16384)));

            var review = await ReviewAsync(table, Spec("long"));

            Assert.Equal(["varchar(700)", "longtext", "varchar(6000)", "varbinary(30000)", "longtext", "longtext"], review.Columns.Select(column => column.TargetType));
            Assert.Equal($"The limit of 9000 characters is not kept: with it as varchar the table's rows would be longer than {Product} takes.", review.Columns[1].Remarks.Single().Text);
            Assert.Equal("The limit of 16384 characters is not kept: varchar has none above 16383.", review.Columns[5].Remarks.Single().Text);
            Assert.Equal(1, await CopiedAsync(table, Spec("long"), ["k", new('漢', 9000), new('漢', 6000), new('F', 60000), new('漢', 16383), new('漢', 16384)]));
            await ExecAsync("DROP TABLE `long`");
            Assert.Equal(1118, (await Assert.ThrowsAsync<MySqlException>(() => ExecAsync(review.CreateTable!.Replace("`a` longtext", "`a` varchar(9000)")))).Number);

            // The last byte that fits: 3 for the null bits and two lengths.
            Assert.Equal("varchar(8191)", (await ReviewAsync(Table(Column("a", SharedType.Text(8191)), Column("b", SharedType.Text(8191))), Spec("t"))).Columns[1].TargetType);
            Assert.Equal(1, await CopiedAsync(Table(Column("a", SharedType.Text(8191)), Column("b", SharedType.Text(8191))), Spec("last"), ["x", "y"]));
            Assert.Equal(1, await CopiedAsync(Table(Column("a", SharedType.Text(16383))), Spec("last2"), ["x"]));
            Assert.Equal(1, await CopiedAsync(Table(Column("a", SharedType.Binary(65532))), Spec("last3"), ["FF"]));

            // A varchar of up to 255 bytes stays in the row's page, which has room for 8,126. MariaDB's CREATE TABLE looks at it, MySQL
            // refuses only the row.
            var many = Table([.. Enumerable.Range(1, 100).Select(i => Column($"c{i}", SharedType.Text(60)))]);
            var types = (await ReviewAsync(many, Spec("many"))).Columns.Select(column => column.TargetType).ToList();
            Assert.Equal(["longtext", "varchar(60)"], types.Distinct());
            var full = Enumerable.Repeat(new string('漢', 60), 100).ToArray();
            Assert.Equal(1, await CopiedAsync(many, Spec("many"), full));
            var short100 = string.Join(", ", Enumerable.Range(1, 100).Select(i => $"c{i} varchar(60)"));
            Assert.Equal(1118, (await Assert.ThrowsAsync<MySqlException>(() => ExecAsync($"CREATE TABLE plain ({short100}) CHARACTER SET utf8mb4; INSERT INTO plain VALUES ({string.Join(", ", full.Select(text => $"'{text}'"))})"))).Number);
        }

        [Fact]
        public async Task A_key_that_the_server_cannot_make_is_left_out_and_the_rest_is_copied()
        {
            async Task<string?> LostAsync(int columns, SharedType type)
            {
                var table = Table([.. Enumerable.Range(1, columns).Select(i => Column($"k{i}", type, key: i))]);
                var review = await ReviewAsync(table, Spec("keyed"));
                var lost = review.Remarks.SingleOrDefault(remark => remark.Weight == TransferRemarkWeight.Loss)?.Text;
                Assert.Equal(1, await CopiedAsync(table, Spec("keyed"), Enumerable.Repeat(type.Kind == SharedTypeKind.Json ? "1" : "11", columns).ToArray()));
                Assert.Equal(lost is null ? $"{columns}" : "0", await _server.TextAsync(_database, "SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'keyed'"));
                Assert.Equal("NO", await _server.TextAsync(_database, "SELECT IS_NULLABLE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'keyed' LIMIT 1"));
                await ExecAsync("DROP TABLE keyed");
                return lost;
            }

            Assert.Equal($"The new table gets no primary key: column k1 of the key is longtext, which {Product} doesn't take in a key.", await LostAsync(1, SharedType.Text()));
            Assert.Equal($"The new table gets no primary key: column k1 of the key is longblob, which {Product} doesn't take in a key.", await LostAsync(2, SharedType.Binary()));
            Assert.Equal($"The new table gets no primary key: column k1 of the key is json, which {Product} doesn't take in a key.", await LostAsync(1, SharedType.Json));
            Assert.Equal($"The new table gets no primary key: its values can take 3,076 bytes, and {Product}'s keys end at 3,072.", await LostAsync(1, SharedType.Text(769)));
            Assert.Equal($"The new table gets no primary key: it has 17 columns, and {Product}'s keys end at 16.", await LostAsync(17, SharedType.Int32));
            Assert.Null(await LostAsync(1, SharedType.Text(768)));
            Assert.Null(await LostAsync(1, SharedType.Binary(3072)));
            Assert.Null(await LostAsync(16, SharedType.Text(48)));
            Assert.Null(await LostAsync(2, SharedType.Decimal(65, 30)));
        }

        // Two keys that are one here: by the collation, or when their seventh digit is cut.
        [Fact]
        public async Task Two_keys_that_the_server_calls_the_same_undo_all()
        {
            var texts = Table(Column("k", SharedType.Text(20), key: 1));
            Assert.Contains($"In a key {Product} compares texts by the table's collation, and some leave out the blanks at the end. When two keys of the source are the same there, as \"a\" and \"A\" often are, the copy fails.",
                (await ReviewAsync(texts, Spec("keyed"))).Notes());
            // The server names the table by its temporary name, the user knows only the other one.
            Assert.Matches(IsMariaDb ? @"^Error 1062 \(23000\): Duplicate entry 'A' for key 'PRIMARY'$" : @"^Error 1062 \(23000\): Duplicate entry 'A' for key 'keyed.PRIMARY'$",
                (await CopyAsync(new FakeTransferSource(texts, [["a"], ["A"]]), Spec("keyed"))).Refusal);

            var times = Table(Column("k", SharedType.DateTime(7), key: 1));
            Assert.Contains("When two keys of the source differ only in the seventh digit of a second, the copy fails.", (await ReviewAsync(times, Spec("timed"))).Notes());
            Assert.Contains("Duplicate entry", (await CopyAsync(new FakeTransferSource(times, [["2026-01-01 00:00:00.1234561"], ["2026-01-01 00:00:00.1234562"]]), Spec("timed"))).Refusal);
        }

        [Fact]
        public async Task A_table_without_rows_is_made_with_its_key()
        {
            var outcome = await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int32, key: 1), Column("v", SharedType.Text()))), Spec("empty"));

            Assert.Equal(0, outcome.Completed.RowsCopied);
            Assert.Contains("PRIMARY KEY (`id`)", await _server.DefinitionAsync(_database, "empty"));
        }

        // MySQL only, which has the setting: a managed server can have it on.
        [Fact]
        public async Task A_server_that_wants_a_key_gets_it_with_the_table()
        {
            if (IsMariaDb)
            {
                return;
            }
            await using var wanted = await _server.WithGlobalAsync("sql_require_primary_key", "1");

            Assert.Equal(1, await CopiedAsync(Table(Column("id", SharedType.Int32, key: 1)), Spec("keyed"), ["1"]));
            Assert.StartsWith("Error 3750 (HY000): ", (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("made"))).Refusal);
        }

        [Fact]
        public async Task The_result_has_the_reviews_words_and_those_of_the_rows()
        {
            var table = new SharedTable
            {
                Schema = "dbo", Name = "source", EstimatedRows = 7, Columns = [Column("id", SharedType.Int32, key: 1, numbered: true), Column("v", SharedType.Decimal())],
                LeftOut = [new LeftOutColumn("shape", "geometry", "it has no text form", false)], Remarks = [new TransferRemark(TransferRemarkWeight.Loss, "Said by the source.")]
            };
            var review = await ReviewAsync(table, Spec("t"));

            var outcome = await CopyAsync(new FakeTransferSource(table, [["1", "1.5"], ["2", null]]), Spec("t"));

            Assert.Equal([.. review.Notes(), "Said by the rows."], outcome.Completed.Notes);
            Assert.Equal(["Said by the source.", $"Column id: {Product} numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands.",
                $"Column v: The source sets no limit to the digits. {Product} needs one: 35 before the point and 30 after it.", "Column shape: Not copied: it has no text form.", "Said by the rows."], outcome.Completed.Notes);
            Assert.Equal(7, outcome.Started!.EstimatedRows);
            Assert.Empty(outcome.Completed.SkippedColumns);
        }

        // ---- Automatic numbering ----

        // The copied rows, and the number of the next one. A 0 stays a 0.
        [Theory]
        [InlineData("smallint", "71", "5", "70", "3")]
        [InlineData("int", "1", "-5", "-50")]
        [InlineData("int", "1", "0")]
        [InlineData("int", "1")]
        [InlineData("bigint", "9223372036854775806", "9223372036854775805")]
        public async Task A_new_table_goes_on_numbering_after_the_copied_rows(string type, string next, params string[] copied)
        {
            var shared = type switch { "smallint" => SharedType.Int16, "int" => SharedType.Int32, _ => SharedType.Int64 };
            var table = Table(Column("v", SharedType.Int32), Column("id", shared, key: 1, numbered: true));

            Assert.Equal(copied.Length, await CopiedAsync(table, Spec("numbered"), [.. copied.Select(number => new[] { "0", number })]));

            Assert.Equal(copied.OrderBy(number => long.Parse(number, CultureInfo.InvariantCulture)), await RowsAsync("SELECT id FROM numbered ORDER BY id"));
            await ExecAsync("INSERT INTO numbered (v) VALUES (1)");
            Assert.Equal([next], await RowsAsync("SELECT id FROM numbered WHERE v = 1"));
            Assert.Equal(type, (await ReviewAsync(table, Spec("other"))).Columns[1].TargetType);
        }

        // Second in the key, not in it, NULL, and more digits than the servers number: each is copied as it is. An error in the last row
        // leaves nothing (CopyAsync looks).
        [Fact]
        public async Task What_cannot_be_an_auto_increment_column_is_a_plain_number_with_its_values()
        {
            var table = Table(Column("k", SharedType.Int32, key: 1), Column("id", SharedType.Int32, key: 2, numbered: true), Column("n", SharedType.Int32, numbered: true),
                Column("d", SharedType.Decimal(20, 0), nullable: false, numbered: true));

            Assert.Equal(2, await CopiedAsync(table, Spec("plain"), ["1", "0", null, "18446744073709551615"], ["1", "7", "8", "9"]));

            Assert.Equal([["1", "0", null, "18446744073709551615"], ["1", "7", "8", "9"]], await StoredAsync("plain"));
            Assert.Equal("0", await _server.TextAsync(_database, "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'plain' AND EXTRA <> ''"));

            Assert.Contains("Duplicate entry", (await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int32, key: 1, numbered: true)), [["1"], ["1"]]), Spec("twice"))).Refusal);
        }

        // The way of Open as script: the table by hand, and then the rows added to it.
        [Fact]
        public async Task The_reviews_table_goes_on_numbering_after_rows_that_are_added()
        {
            var table = Table(Column("id", SharedType.Int32, key: 1, numbered: true), Column("v", SharedType.Int32));
            await ExecAsync((await ReviewAsync(table, Spec("target"))).CreateTable!);

            Assert.Equal(1, await CopiedAsync(table, Append, ["41", "0"]));

            await ExecAsync("INSERT INTO target (v) VALUES (1)");
            Assert.Equal(["42"], await RowsAsync("SELECT id FROM target WHERE v = 1"));
        }

        // Written numbers move an auto-increment column, but no sequence.
        [Fact]
        public async Task A_sequence_that_numbers_an_existing_table_is_said()
        {
            if (!IsMariaDb)
            {
                return;
            }
            await ExecAsync("CREATE SEQUENCE `its ``numbers`; CREATE TABLE target (id bigint DEFAULT nextval(`its ``numbers`), v int)");

            var outcome = await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int64), Column("v", SharedType.Int32)), [["1", "0"]]), Append);

            Assert.Equal(["Column id: The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken.", "Said by the rows."], outcome.Completed.Notes);
            await ExecAsync("INSERT INTO target (v) VALUES (1)");
            Assert.Equal(["1|0", "1|1"], await RowsAsync("SELECT id, v FROM target ORDER BY v"));
        }

        // ---- Values that stop the copy ----

        private static SharedType TypeOf(string type)
        {
            var parts = type.Split('(', ',', ')');
            int? Number(int i) => parts.Length > i && int.TryParse(parts[i], CultureInfo.InvariantCulture, out var number) ? number : null;
            return parts[0] switch
            {
                "Boolean" => SharedType.Boolean, "Int32" => SharedType.Int32, "Int64" => SharedType.Int64, "Float32" => SharedType.Float32, "Float64" => SharedType.Float64, "Json" => SharedType.Json, "Uuid" => SharedType.Uuid,
                "Binary" => SharedType.Binary(Number(1)), "Date" => SharedType.Date,
                "Decimal" => Number(1) is { } precision ? SharedType.Decimal(precision, Number(2)!.Value) : SharedType.Decimal(),
                "Text" => SharedType.Text(Number(1)), "DateTime" => SharedType.DateTime(Number(1)!.Value), "Instant" => SharedType.Instant(Number(1)!.Value), "Time" => SharedType.Time(Number(1)!.Value),
                _ => throw new ArgumentException(type)
            };
        }

        public static TheoryData<string, string, string> RefusedByANewTable => new()
        {
            { "Decimal", "1" + new string('0', 35), "decimal(65,30) has room for 35 digits before the point, and the value has more" },
            { "Decimal", "0." + new string('0', 30) + "1", "decimal(65,30) keeps 30 decimal places, and the value has more" },
            { "Decimal(70,10)", "1" + new string('0', 55), "decimal(65,10) has room for 55 digits before the point, and the value has more" },
            { "Float64", "NaN", "double has no NaN and no infinite number" },
            { "Float32", "-Infinity", "float has no NaN and no infinite number" }
        };

        [Theory]
        [MemberData(nameof(RefusedByANewTable))]
        public async Task A_value_that_the_new_column_cannot_hold_stops_the_copy(string kind, string value, string problem)
        {
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", TypeOf(kind)));
            Assert.Equal(value, SharedValue.Read(TypeOf(kind), value).Text);

            var outcome = await CopyAsync(new FakeTransferSource(table, [["7", null], ["8", value], ["9", null]]), Spec("refused"));

            Assert.NotNull((await ReviewAsync(table, Spec("refused"))).Columns[1].StopsIf);
            var error = Assert.IsType<TransferValueException>(outcome.Error);
            Assert.Equal($"Row 2, column v: {problem}.", error.Message);
            Assert.StartsWith($"The row with id = 8, column v: {problem}. The value is \"", error.MessageWithValue);
        }

        // As deep as the server takes it, and one level more.
        [Fact]
        public async Task JSON_that_the_server_cannot_hold_stops_the_copy()
        {
            var levels = IsMariaDb ? 31 : 100;
            string Deep(int count) => new string('[', count) + new string(']', count);
            var table = Table(Column("v", SharedType.Json));

            Assert.Equal(1, await CopiedAsync(table, Spec("deep"), [Deep(levels)]));
            Assert.Equal($"JSON has more than {levels} levels or half of a surrogate pair in a text", (await ReviewAsync(table, Spec("t"))).Columns[0].StopsIf);
            Assert.StartsWith($"Row 2, column v: its JSON has more than {levels} levels, the most that {Product} takes.", (await CopyAsync(new FakeTransferSource(table, [["1"], [Deep(levels + 1)]]), Spec("t"))).Refusal);
            Assert.StartsWith("Row 1, column v: it isn't valid JSON.", (await CopyAsync(new FakeTransferSource(table, [["\"\\ud800\""]]), Spec("t"))).Refusal);
        }

        // MariaDB's uuid refuses some. The app says so first, and without it the server would.
        [Fact]
        public async Task A_UUID_that_the_server_does_not_take_stops_the_copy()
        {
            const string other = "01234567-89ab-cdef-0123-456789abcdef";
            var table = Table(Column("v", SharedType.Uuid));

            var outcome = await CopyAsync(new FakeTransferSource(table, [[other]]), Spec("t"));

            if (!IsMariaDb)
            {
                Assert.Equal(1, outcome.Completed.RowsCopied);
                return;
            }
            Assert.StartsWith("Row 1, column v: MariaDB takes no UUID with 8 to f as its 13th digit and 01 to 80 as its 17th and 18th. ", outcome.Refusal);
            Assert.Equal("MariaDB doesn't take a UUID (with 8 to f as its 13th digit and 01 to 80 as its 17th and 18th)", (await ReviewAsync(table, Spec("t"))).Columns[0].StopsIf);
            Assert.Contains("Incorrect uuid value", (await Assert.ThrowsAsync<MySqlException>(() => ExecAsync($"CREATE TABLE u (v uuid); INSERT INTO u VALUES ('{other}')"))).Message);
        }

        [Fact]
        public async Task Numbers_at_random_come_back_as_they_were()
        {
            var random = new Random(211);
            var table = Table(Column("f4", SharedType.Float32), Column("f8", SharedType.Float64), Column("d", SharedType.Decimal()));
            var rows = Enumerable.Range(0, 20_000).Select(_ =>
            {
                float single;
                do { single = BitConverter.Int32BitsToSingle((int)random.NextInt64(int.MinValue, 1L + int.MaxValue)); } while (!float.IsFinite(single));
                double number;
                do { number = BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue)); } while (!double.IsFinite(number));
                string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)random.Next('0', '9' + 1)));
                return new string?[] { SharedValue.FromSingle(single), SharedValue.FromDouble(number), SharedValue.Read(SharedType.Decimal(), $"{(random.Next(2) == 0 ? "-" : "")}{Digits(random.Next(1, 36))}.{Digits(random.Next(1, 31))}").Text };
            }).ToArray();

            Assert.Equal(20_000, await CopiedAsync(table, Spec("numbers"), rows));
            Assert.Equal(rows, (await StoredAsync("numbers")).Select(row => new[] { row[0], row[1], SharedValue.Read(SharedType.Decimal(), row[2]!).Text }));
        }

        // ---- An existing table ----

        [Fact]
        public async Task Rows_are_added_to_columns_of_other_types()
        {
            await ExecAsync($$"""
                CREATE TABLE target (
                    Id bigint unsigned NOT NULL PRIMARY KEY, bi bit(1), b8 bit(8), yn enum('yes', 'no'), se set('a', 'b', 'c'), ye year, de decimal(10,2) unsigned, dz int(8) zerofill, fl float, fd double(10,3),
                    ch char(40), tt tinytext, la varchar(50) CHARACTER SET latin1, u3 varchar(50) CHARACTER SET utf8mb3, uu {{(IsMariaDb ? "uuid" : "char(36)")}}, js json, bin binary(3), bl blob,
                    dt datetime(3), da date, ti time(6), extra int DEFAULT 5, ts timestamp(6) NULL, i8 text);
                INSERT INTO target (Id) VALUES (1);
                """);
            var table = Table(Column("ID", SharedType.Int32, key: 1), Column("bi", SharedType.Boolean), Column("b8", SharedType.Int64), Column("yn", SharedType.Text()), Column("se", SharedType.Text()), Column("ye", SharedType.Int32),
                Column("de", SharedType.Float64), Column("dz", SharedType.Decimal()), Column("fl", SharedType.Decimal(5, 2)), Column("fd", SharedType.Text()), Column("ch", SharedType.Instant(3)), Column("tt", SharedType.Json),
                Column("la", SharedType.Text()), Column("u3", SharedType.Text()), Column("uu", SharedType.Text()), Column("js", SharedType.Text()), Column("bin", SharedType.Binary()), Column("bl", SharedType.Binary()),
                Column("dt", SharedType.Date), Column("da", SharedType.Text()), Column("ti", SharedType.Text()), Column("ts", SharedType.Instant(7)), Column("i8", SharedType.Int64), Column("nowhere", SharedType.Int32));

            var outcome = await CopyAsync(new FakeTransferSource(table,
                ["2", "true", "255", "no", "a,c", "1901", "-0", "42", "999.99", "1234.567", "2026-02-01 10:00:00.5+02:00", "{\"a\":1}", "Grüße € end  ", "漢字 ", "01234567-89ab-cdef-8123-456789abcdef", " {\"a\": 1} ", "00FF00", "",
                    "0001-01-01", "2026-02-01", "10:00:00.123456", "2026-02-01 10:00:00.1234567+02:00", "-9223372036854775808", "1"],
                ["3", "false", "0", "yes", "", "0", "12345678.25", "0", "0.1", "-0.5", "0001-01-01 00:00:00+00:00", "null", "", "", null, null, null, null, null, null, null, "1970-01-01 00:00:01+00:00", null, null]), Append);

            Assert.Equal(["nowhere"], outcome.Completed.SkippedColumns);
            Assert.Equal((string[])[
                "1|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|<null>|5|<null>|<null>",
                $"2|1|255|no|a,c|1901|0.00|00000042|999.99|1234.567|2026-02-01 10:00:00.5+02:00|{{\"a\":1}}|Grüße € end  |漢字 |01234567-89ab-cdef-8123-456789abcdef|{(IsMariaDb ? " {\"a\": 1} " : "{\"a\": 1}")}|00FF00||0001-01-01 00:00:00.000|2026-02-01|10:00:00.123456|5|2026-02-01 08:00:00.123456|-9223372036854775808",
                "3|0|0|yes||0000|12345678.25|00000000|0.1|-0.500|0001-01-01 00:00:00+00:00|null|||<null>|<null>|<null>|<null>|<null>|<null>|<null>|5|1970-01-01 00:00:01.000000|<null>"],
                await RowsAsync("SELECT Id, bi + 0, b8 + 0, yn, se, CAST(ye AS CHAR), de, CAST(dz AS CHAR), CAST(fl AS CHAR), CAST(fd AS CHAR), ch, tt, la, u3, uu, CAST(js AS CHAR), HEX(bin), HEX(bl), CAST(dt AS CHAR), CAST(da AS CHAR), CAST(ti AS CHAR), extra, CAST(ts AS CHAR), i8 FROM target ORDER BY Id"));
            var review = await ReviewAsync(table, Append);
            Assert.Equal(["a number is NaN or infinite, or has more than 8 digits before the point or more than 2 after it, or if a number is negative"], review.Columns.Where(column => column.Name == "de").Select(column => column.StopsIf));
            Assert.Equal(["Loss: Not copied: the target has no column of that name."], review.Columns[^1].Remarks.Select(remark => $"{remark.Weight}: {remark.Text}"));
            Assert.Null(review.CreateTable);
        }

        // Written in the server's zone, a moment of the hour that comes twice in autumn would be two moments, and one of spring none.
        [Fact]
        public async Task A_timestamp_keeps_the_moment_in_every_zone()
        {
            await using var zone = await _server.WithGlobalAsync("time_zone", "+05:30");
            await ExecAsync("""
                CREATE TABLE target (id int PRIMARY KEY, ts timestamp(3) NULL, made timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP, own datetime(3) DEFAULT CURRENT_TIMESTAMP(3),
                    word varchar(40) DEFAULT (CONCAT(NOW(), '')))
                """);
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("ts", SharedType.Instant(3)), Column("made", SharedType.Instant(0)));

            var outcome = await CopyAsync(new FakeTransferSource(table, ["1", "2026-02-01 10:00:00.123+02:00", "2001-01-01 00:00:00+00:00"], ["2", null, "2001-01-01 00:00:00-01:00"]), Append);

            Assert.Equal(["1|2026-02-01 08:00:00.123|2001-01-01 00:00:00", "2|<null>|2001-01-01 01:00:00"], (await RowsAsync("SELECT id, CAST(ts AS CHAR), CAST(made AS CHAR) FROM target ORDER BY id")));
            // The target's own time is the one it has without the copy: the server's zone.
            Assert.Equal("1", await _server.TextAsync(_database, "SELECT MIN(own BETWEEN UTC_TIMESTAMP() + INTERVAL 325 MINUTE AND UTC_TIMESTAMP() + INTERVAL 331 MINUTE) FROM target"));
            Assert.Contains($"Column ts: {Product} keeps the moment, not the offset it was written in.", outcome.Completed.Notes);
            Assert.Contains("The copy runs in UTC, because it writes timestamps. If the columns that the server fills (`word`) use the current time or a timestamp, they have it in UTC.", outcome.Completed.Notes);
        }

        public static TheoryData<string, string, string, string> RefusedByAnExistingColumn => new()
        {
            { "Int64", "tinyint", "128", "takes a whole number from -128 to 127" },
            { "Int64", "tinyint unsigned", "-1", "takes a whole number from 0 to 255" },
            { "Decimal", "bigint unsigned", "18446744073709551616", "takes a whole number from 0 to 18446744073709551615" },
            { "Decimal", "int", "0.5", "takes a whole number from -2147483648 to 2147483647" },
            { "Float64", "bigint", "1E+300", "takes a whole number from -9223372036854775808 to 9223372036854775807" },
            { "Float64", "int", "NaN", "takes a whole number from -2147483648 to 2147483647" },
            { "Text", "int", "007", "the text isn't written exactly as a value of the target's type int is" },
            { "Int32", "bit(3)", "8", "bit(3) takes a whole number from 0 to 7" },
            { "Int32", "year", "26", "a year is 0 or from 1901 to 2155" },
            { "Decimal", "decimal(4,2)", "1.005", "decimal(4,2) keeps 2 decimal places, and the value has more" },
            { "Decimal", "decimal(4,2)", "100", "decimal(4,2) has room for 2 digits before the point, and the value has more" },
            { "Decimal", "decimal(4,2) unsigned", "-1", "decimal(4,2) unsigned takes no negative number" },
            { "Float64", "decimal(4,2)", "Infinity", "decimal(4,2) has no NaN and no infinite number" },
            { "Float64", "float", "0.1234567891", "float keeps about 7 digits and would change the value" },
            { "Float64", "float", "1E+39", "float keeps about 7 digits and would change the value" },
            { "Int64", "double", "9007199254740993", "double keeps about 15 digits and would change the value" },
            { "Float64", "double(10,3)", "0.0005", "double(10,3) keeps 3 decimal places, and the value has more" },
            { "Float64", "double unsigned", "-1", "double unsigned takes no negative number" },
            { "DateTime(6)", "datetime(3)", "2026-01-01 00:00:00.1234", "datetime(3) keeps 3 digits of a second's fraction, and the value has more" },
            { "DateTime(7)", "datetime", "2026-01-01 00:00:00.1", "datetime keeps no digits of a second's fraction, and the value has more" },
            { "Text", "datetime(6)", "2026-01-01 00:00:00.1234567", "datetime(6) keeps 6 digits of a second's fraction, and the value has more" },
            { "Text", "datetime", "2026-01-01", "the text isn't written exactly as a value of the target's type datetime is" },
            { "Time(3)", "time", "10:00:00.5", "time keeps no digits of a second's fraction, and the value has more" },
            { "Instant(0)", "timestamp NULL", "1970-01-01 00:00:00+00:00", "is from 1970-01-01 00:00:01 to " },
            { "Instant(0)", "timestamp NULL", "2106-02-07 06:28:16+00:00", "is from 1970-01-01 00:00:01 to " },
            { "Text", "varchar(3)", "ab  ", "it has 4 characters, more than varchar(3) has room for" },
            { "Text", "char(3)", "a ", "char keeps no blanks at the end of a text" },
            { "Text", "tinytext CHARACTER SET utf8mb4", new string('é', 128), "it has 256 bytes, more than tinytext has room for" },
            { "Text", "text CHARACTER SET utf8mb4", new string(' ', 65536), "it has 65536 bytes, more than text has room for" },
            { "Decimal", "varchar(3)", "1.25", "it has 4 characters, more than varchar(3) has room for" },
            { "Text", "varchar(5) CHARACTER SET latin1", "aж", "the column's character set, latin1, doesn't have one of its characters, or takes it for another one" },
            { "Text", "text CHARACTER SET utf8mb3", "\U0001F600", "the column's character set, utf8mb3, doesn't have one of its characters, or takes it for another one" },
            { "Text", "enum('a','b')", "A", "it isn't one of the column's values, written exactly as they are defined" },
            { "Text", "enum('a','b')", "1", "it isn't one of the column's values, written exactly as they are defined" },
            { "Text", "set('a','b')", "b,a", "it isn't one or more of the column's values, each once, in the order in which they are defined" },
            { "Text", "json", "{a}", "it isn't valid JSON" },
            { "Binary", "binary(2)", "FF", "it has 1 bytes, and binary(2) takes exactly 2" },
            { "Binary", "varbinary(2)", "FFFFFF", "it has 3 bytes, more than varbinary(2) has room for" }
        };

        // The app finds these, so it knows the row and the column and names the value.
        [Theory]
        [MemberData(nameof(RefusedByAnExistingColumn))]
        public async Task A_value_that_an_existing_column_cannot_hold_stops_the_copy(string kind, string target, string value, string problem)
        {
            await ExecAsync($"CREATE TABLE target (id int, v {target})");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", TypeOf(kind)));
            Assert.Equal(value, SharedValue.Read(TypeOf(kind), value).Text);

            var outcome = await CopyAsync(new FakeTransferSource(table, [["7", null], ["8", value], ["9", null]]), Append);

            Assert.NotNull((await ReviewAsync(table, Append)).Columns[1].StopsIf);
            var error = Assert.IsType<TransferValueException>(outcome.Error);
            Assert.Null(error.InnerException);
            Assert.StartsWith("Row 2, column v: ", error.Message);
            // MariaDB writes int(11), and utf8mb3 has two names.
            Assert.Contains(problem.Replace("type int is", $"type {(IsMariaDb ? "int(11)" : "int")} is"), error.Message);
            Assert.StartsWith("The row with id = 8, column v: ", error.MessageWithValue);
            Assert.Contains(" The value is \"", error.MessageWithValue);
        }

        // Only the server knows what it can read as an address, and what a rule of the table says.
        [Fact]
        public async Task A_value_that_the_server_refuses_stops_the_copy()
        {
            await ExecAsync("CREATE TABLE parent (id int PRIMARY KEY); INSERT INTO parent VALUES (1); "
                + "CREATE TABLE target (id int PRIMARY KEY, p int, u int UNIQUE, c int, CONSTRAINT fk_p FOREIGN KEY (p) REFERENCES parent (id), CONSTRAINT ck_c CHECK (c < 5)); INSERT INTO target VALUES (1, 1, 1, 1)");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("p", SharedType.Int32), Column("u", SharedType.Int32), Column("c", SharedType.Int32));

            Assert.Matches(@"^Error 1452 \(23000\): .*fk_p", (await CopyAsync(new FakeTransferSource(table, ["2", "1", "2", "1"], ["3", "7", "3", "1"]), Append)).Refusal);
            Assert.Matches(@"^Error 1062 \(23000\): Duplicate entry '1' for key", (await CopyAsync(new FakeTransferSource(table, ["2", "1", "2", "1"], ["1", "1", "3", "1"]), Append)).Refusal);
            Assert.Matches(@"^Error 1062 \(23000\): Duplicate entry '1' for key .*u", (await CopyAsync(new FakeTransferSource(table, ["2", "1", "1", "1"]), Append)).Refusal);
            Assert.Matches(IsMariaDb ? @"^Error 4025 \(23000\): .*ck_c" : @"^Error 3819 \(HY000\): .*ck_c", (await CopyAsync(new FakeTransferSource(table, ["2", "1", "2", "5"]), Append)).Refusal);

            if (IsMariaDb)
            {
                await ExecAsync("CREATE TABLE addresses (id int, a inet6)");
                var addresses = Table(Column("id", SharedType.Int32, key: 1), Column("a", SharedType.Text()));
                var spec = Spec("addresses", TableCopyMode.Append);
                Assert.Equal("MariaDB can't read a text as inet6", (await ReviewAsync(addresses, spec)).Columns[1].StopsIf);
                // In the second statement of more than one: the row's number counts all of them.
                var rows = Enumerable.Range(1, 60_000).Select(i => new string?[] { $"{i}", i == 50_001 ? "nowhere" : "2001:DB8::1" }).ToArray();
                var error = Assert.IsType<TransferValueException>((await CopyAsync(new FakeTransferSource(addresses, rows), spec)).Error);
                Assert.Equal(("a", 50_001L), (error.Column, error.Row));
                Assert.StartsWith("The row with id = 50001, column a: Error 1292 (22007): Incorrect inet6 value: 'nowhere' for column", error.MessageWithValue);
                Assert.EndsWith("The value is \"nowhere\".", error.MessageWithValue);
                // The server's words have the value in them: with an inner exception they stay out of the log.
                Assert.NotNull(error.InnerException);
                Assert.Equal(1, await CopiedAsync(addresses, spec, ["1", "2001:DB8:0::1"]));
                Assert.Equal(["2001:db8::1"], await RowsAsync("SELECT a FROM addresses"));
            }
        }

        // By its text the server would take the first member that its collation calls the same, and that without an error.
        [Fact]
        public async Task A_member_is_the_very_one_and_not_one_that_is_the_same_for_the_server()
        {
            var many = string.Join(",", Enumerable.Range(3, 62).Select(i => $"'m{i}'"));
            await ExecAsync($"SET SESSION sql_mode = ''; CREATE TABLE target (id int, e enum('a','A','é','e','','2','😀') CHARACTER SET utf8mb4, s set('a','A',{many}) CHARACTER SET utf8mb4)");
            var table = Table(Column("id", SharedType.Int32), Column("e", SharedType.Text()), Column("s", SharedType.Text()));

            Assert.Equal(6, await CopiedAsync(table, Append, ["1", "A", "A"], ["2", "a", "a,A,m64"], ["3", "e", "a"], ["4", "é", ""], ["5", "", "m64"], ["6", "2", null]));

            Assert.Equal(["1|A|A", "2|a|a,A,m64", "3|e|a", "4|é|", "5||m64", "6|2|<null>"], await RowsAsync("SELECT id, e, s FROM target ORDER BY id"));
            // The catalog shows the emoji as a ?, so the app takes the value for a member. The server knows that it is none.
            Assert.StartsWith("The row with ", (await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int32, key: 1), Column("e", SharedType.Text())), [["7", "?"]]), Append)).Refusal);
        }

        [Fact]
        public async Task A_NULL_for_a_column_that_takes_none_stops_the_copy()
        {
            // Left to the server, the first would be the next number and the second the current time.
            await ExecAsync("CREATE TABLE target (id int AUTO_INCREMENT PRIMARY KEY, made timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP, w int NOT NULL DEFAULT 3)");
            var table = Table(Column("id", SharedType.Int32), Column("made", SharedType.Instant(0)), Column("w", SharedType.Int32));

            Assert.Equal("a value is NULL", (await ReviewAsync(table, Append)).Columns[0].StopsIf);
            for (var i = 0; i < 3; i++)
            {
                string?[] row = ["1", "2026-01-01 00:00:00+00:00", "1"];
                row[i] = null;
                Assert.Equal($"Row 1, column {table.Columns[i].Name}: the target's column takes no NULL.", (await CopyAsync(new FakeTransferSource(table, [row]), Append)).Refusal);
            }
        }

        [Fact]
        public async Task What_speaks_against_an_existing_table_is_in_the_review()
        {
            await ExecAsync("CREATE TABLE target (a int, b int NOT NULL, c int NOT NULL DEFAULT 5, g int AS (a * 2) STORED, p point, e enum('x')); CREATE VIEW a_view AS SELECT * FROM target; CREATE TABLE old (a int) ENGINE = MyISAM");
            async Task<string?> BlockerAsync(SharedTable source, TableCopySpec spec)
            {
                var blocker = (await ReviewAsync(source, spec)).Blocker;
                var rows = new FakeTransferSource(source, [[.. source.Columns.Select(_ => "1")]]);
                Assert.Equal(blocker, (await CopyAsync(rows, spec)).Refusal);
                Assert.Null(rows.Asked);
                return blocker;
            }

            Assert.Equal("Column b of the target takes no NULL and has no default, and no column of the source goes into it.", await BlockerAsync(Table(Column("a", SharedType.Int32)), Append));
            Assert.Equal("No column of the table can be copied.", (await ReviewAsync(Table(Column("z", SharedType.Int32)), Append)).Blocker);
            Assert.Equal("Column p: Its values can't go into the target's column, which is point.", await BlockerAsync(Table(Column("b", SharedType.Int32), Column("p", SharedType.Text())), Append));
            Assert.Equal("Column e: Its values can't go into the target's column, which is enum.", await BlockerAsync(Table(Column("b", SharedType.Int32), Column("e", SharedType.Int32)), Append));
            Assert.Equal("The table old uses the storage engine MyISAM, which can't undo a copy that fails half-way. Copy into a new table instead.", await BlockerAsync(Table(Column("a", SharedType.Int32)), Spec("old", TableCopyMode.Append)));

            var generated = await CopyAsync(new FakeTransferSource(Table(Column("b", SharedType.Int32), Column("a", SharedType.Int32), Column("g", SharedType.Int32)), [["1", "2", "9"]]), Append);
            Assert.Equal($"Column g: Not copied: {Product} fills the target's column itself.", generated.Completed.Notes[0]);
            Assert.Equal(["2|1|5|4"], await RowsAsync("SELECT a, b, c, g FROM target"));

            foreach (var spec in new[] { Spec("nothing", TableCopyMode.Append), Spec("a_view", TableCopyMode.Append) })
            {
                var message = $"Table {spec.TargetTable} was not found in {_database}.";
                Assert.Equal(message, (await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ReviewAsync(OneNumber, spec))).Message);
                Assert.Equal(message, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), spec)).Refusal);
            }
            Assert.Equal($"Table mysql.target was not found in {_database}.", (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("target", TableCopyMode.Append, "mysql"))).Refusal);
        }

        // 0 stays 0, and the next number is one that is free.
        [Fact]
        public async Task An_auto_increment_column_takes_the_copied_numbers()
        {
            await ExecAsync("CREATE TABLE target (id int AUTO_INCREMENT PRIMARY KEY, v int); INSERT INTO target (v) VALUES (1)");

            Assert.Equal(3, await CopiedAsync(Table(Column("id", SharedType.Int32, key: 1, numbered: true)), Append, ["0"], ["-5"], ["70"]));

            await ExecAsync("INSERT INTO target (v) VALUES (2)");
            Assert.Equal(["-5", "0", "1", "70", "71"], await RowsAsync("SELECT id FROM target ORDER BY id"));
        }

        // Tables that MySQL and MariaDB make in another way: with partitions, with a hidden column, with a history.
        [Fact]
        public async Task Rows_are_added_to_unusual_tables()
        {
            await ExecAsync("CREATE TABLE parts (id int PRIMARY KEY) PARTITION BY RANGE (id) (PARTITION p0 VALUES LESS THAN (10), PARTITION p1 VALUES LESS THAN (20)); "
                + $"CREATE TABLE hidden (id int PRIMARY KEY, h int {(IsMariaDb ? "INVISIBLE DEFAULT 4" : "DEFAULT 4 INVISIBLE")})" + (IsMariaDb ? "; CREATE TABLE past (id int PRIMARY KEY) WITH SYSTEM VERSIONING; CREATE SEQUENCE numbers" : ""));
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("h", SharedType.Int32));

            Assert.Equal(2, await CopiedAsync(table, Spec("parts", TableCopyMode.Append), ["1", "1"], ["11", "1"]));
            Assert.Equal(1, await CopiedAsync(table, Spec("hidden", TableCopyMode.Append), ["1", "7"]));
            Assert.Equal(["1|7"], await RowsAsync("SELECT id, h FROM hidden"));
            Assert.StartsWith("Error 1526 (HY000): ", (await CopyAsync(new FakeTransferSource(table, [["2", "1"], ["20", "1"]]), Spec("parts", TableCopyMode.Append))).Refusal);
            if (IsMariaDb)
            {
                Assert.Equal(1, await CopiedAsync(table, Spec("past", TableCopyMode.Append), ["1", "1"]));
                Assert.Equal($"Table numbers was not found in {_database}.", (await CopyAsync(new FakeTransferSource(table, [["1", "1"]]), Spec("numbers", TableCopyMode.Append))).Refusal);
            }
        }

        [Fact]
        public async Task Triggers_run_and_an_error_of_theirs_names_no_row()
        {
            await ExecAsync("CREATE TABLE logged (v varchar(3)); CREATE TABLE target (id int, v varchar(20)); CREATE TRIGGER t BEFORE INSERT ON target FOR EACH ROW BEGIN SET NEW.v = UPPER(NEW.v); INSERT INTO logged VALUES (NEW.v); END");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", SharedType.Text(20)));
            Assert.Contains("The target has triggers. Those for new rows run, and may change the copied rows or other tables.", (await ReviewAsync(table, Append)).Notes());

            // Not CopyAsync: the trigger writes to another table.
            await using var client = await ConnectAsync();
            await client.TransferWriter.Write(new FakeTransferSource(table, [["1", "a"], ["2", "b"]]), Append, _ => Task.CompletedTask, _ => Task.CompletedTask);
            Assert.Equal(["1|A", "2|B"], await RowsAsync("SELECT id, v FROM target ORDER BY id"));

            var refusal = (await CopyAsync(new FakeTransferSource(table, [["3", "c"], ["4", "long"]]), Append)).Refusal;
            // Truncated on MySQL, too long on MariaDB.
            Assert.Matches("^Error (1265|1406) .* for column 'v'", refusal);
            Assert.EndsWith(" The target has triggers, or may have some that this user can't see, so the row isn't known: this can be about a row that one of them wrote.", refusal);
        }

        // ---- While it runs ----

        [Fact]
        public async Task A_slow_source_and_the_progress()
        {
            var outcome = await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(4, i => Task.Delay(500))), Spec("made"));

            Assert.Equal(4, outcome.Completed.RowsCopied);
            Assert.Equal([1L, 2, 3, 4, 4], outcome.Progress);
        }

        // The server ends a session that waits for longer than this.
        [Theory]
        [InlineData(TableCopyMode.Create)]
        [InlineData(TableCopyMode.Append)]
        public async Task A_source_that_pauses_for_longer_than_the_server_waits(TableCopyMode mode)
        {
            await ExecAsync("CREATE TABLE target (id int)");
            await using var wait = await _server.WithGlobalAsync("wait_timeout", "2");
            await using var idle = IsMariaDb ? await _server.WithGlobalAsync("idle_transaction_timeout", "1") : null;

            var outcome = await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(2, i => i == 2 ? Task.Delay(4000) : Task.CompletedTask)), mode == TableCopyMode.Create ? Spec("made") : Append);

            Assert.Equal(2, outcome.Completed.RowsCopied);
        }

        [Fact]
        public async Task An_error_of_the_source_is_passed_on_as_it_is()
        {
            foreach (var error in new Exception[] { new InvalidScriptException("The connection to the source server broke during the copy."), new InvalidOperationException("Something else."), new IOException("Read."), new TransferValueException(OneNumber, OneNumber.Columns, ["x"], 1, 0, "it isn't a number") })
            {
                Assert.Same(error, (await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(200_000, i => i == 170_000 ? throw error : Task.CompletedTask)), Spec("made"))).Error);
            }
        }

        [Fact]
        public async Task An_error_of_the_caller_ends_the_copy()
        {
            await using var client = await ConnectAsync();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(int.MaxValue));

            Assert.Equal("gone", (await Assert.ThrowsAsync<IOException>(() => client.TransferWriter.Write(source, Spec("made"), _ => Task.CompletedTask, _ => throw new IOException("gone")))).Message);
            Assert.Equal("early", (await Assert.ThrowsAsync<IOException>(() => client.TransferWriter.Write(new FakeTransferSource(OneNumber, [["1"]]), Spec("made"), _ => throw new IOException("early"), _ => Task.CompletedTask))).Message);

            Assert.False(source.IsReading);
            Assert.Equal(["neighbour"], await RowsAsync("SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE()"));
        }

        // A row longer than one statement may be, and the longest that fits.
        [Fact]
        public async Task A_row_that_is_too_long_for_the_server_names_the_row()
        {
            await using var packet = await _server.WithGlobalAsync("max_allowed_packet", $"{4 * 1024 * 1024}");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("a", SharedType.Text()), Column("v", SharedType.Text()));
            Assert.Contains("The server takes at most 4,194,304 bytes in one statement (max_allowed_packet). A row that is longer stops the copy.", (await ReviewAsync(table, Spec("t"))).Notes());

            Assert.Equal(3, await CopiedAsync(table, Spec("fits"), ["1", "x", "y"], ["2", "x", new('x', 4 * 1024 * 1024 - 2000)], ["3", "x", "y"]));
            var error = Assert.IsType<TransferValueException>((await CopyAsync(new FakeTransferSource(table, [["1", "x", "y"], ["2", "x", new('x', 4 * 1024 * 1024)], ["3", "x", "y"]]), Spec("t"))).Error);

            Assert.Equal("Row 2, column v: the row is too long: the target server takes at most 4,194,304 bytes in one statement (max_allowed_packet).", error.Message);
        }

        [Fact]
        public async Task Without_the_rights_nothing_happens()
        {
            await ExecAsync($"CREATE TABLE target (id int); CREATE USER '{_login}'@'%' IDENTIFIED BY 'Writer-1-writer'; "
                + $"GRANT SELECT, CREATE ON {_database}.* TO '{_login}'@'%'; GRANT INSERT ON {_database}.target TO '{_login}'@'%'");
            Assert.StartsWith("A copy into a new table needs the privileges CREATE, INSERT, ALTER and DROP on the target database. Error 1142 (42000): ", (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("made"), user: _login)).Refusal);
            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Append, user: _login)).Completed.RowsCopied);
            Assert.StartsWith("Error 1142 (42000): INSERT command denied", (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("neighbour", TableCopyMode.Append), user: _login)).Refusal);
        }

        // What the copy sets in its session is gone when the next user of the pool gets it.
        [Fact]
        public async Task The_session_is_left_as_it_was()
        {
            await ExecAsync("CREATE TABLE target (ts timestamp NULL)");
            const string settings = "SELECT CONCAT_WS('|', CONNECTION_ID(), @@SESSION.sql_mode, @@SESSION.time_zone, @@SESSION.foreign_key_checks, @@SESSION.lock_wait_timeout, @@SESSION.wait_timeout, @@SESSION.lc_messages, @@SESSION.autocommit)";
            async Task<string> SettingsAsync(IDatabaseClient client)
            {
                await using var command = new MySqlCommand(settings, ((MySqlClient)client).Connection);
                return (string)(await command.ExecuteScalarAsync())!;
            }
            string before;
            await using (var client = await ConnectAsync())
            {
                before = await SettingsAsync(client);
                await client.TransferWriter.Review(Table(Column("ts", SharedType.Instant(0))), Append);
                await client.TransferWriter.Write(new FakeTransferSource(Table(Column("ts", SharedType.Instant(0))), [["2026-01-01 00:00:00+00:00"]]), Append, _ => Task.CompletedTask, _ => Task.CompletedTask);
                Assert.NotEqual(before, await SettingsAsync(client));
            }
            await using var next = await ConnectAsync();
            Assert.Equal(before, await SettingsAsync(next));
        }

        // ---- Stop ----

        [Fact]
        public async Task Stop_while_the_source_is_read()
        {
            using var stop = new CancellationTokenSource();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(int.MaxValue, async i =>
            {
                if (i == 120_000)
                {
                    await stop.CancelAsync();
                    // Stop is passed on by another thread.
                    await Task.Delay(200);
                }
            }));

            Assert.IsAssignableFrom<OperationCanceledException>((await CopyAsync(source, Spec("made"), stop.Token)).Error);
            Assert.InRange(source.Given, 119_999, 120_000);
        }

        // Before the thread that passes it on has done so: no further row is asked for, and rows that are all sent aren't saved.
        [Fact]
        public async Task A_stop_counts_at_once()
        {
            await ExecAsync("CREATE TABLE target (id int)");
            for (var i = 0; i < 10; i++)
            {
                using var early = new CancellationTokenSource();
                // These rows know no Stop.
                async IAsyncEnumerable<string?[]> DeafAsync()
                {
                    for (var row = 1; row <= 500; row++)
                    {
                        if (row == 3)
                        {
                            early.Cancel();
                        }
                        yield return [SharedValue.FromInteger(row)];
                    }
                    await Task.CompletedTask;
                }
                var source = new FakeTransferSource(OneNumber, DeafAsync());
                Assert.IsAssignableFrom<OperationCanceledException>((await CopyAsync(source, Append, early.Token)).Error);
                Assert.Equal(3, source.Given);

                using var late = new CancellationTokenSource();
                await using var client = await ConnectAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TransferWriter.Write(new FakeTransferSource(OneNumber, [["1"]]), Append, _ => Task.CompletedTask, _ =>
                {
                    late.Cancel();
                    return Task.CompletedTask;
                }, late.Token));
            }
            Assert.Empty(await RowsAsync("SELECT * FROM target"));
        }

        // Another session holds the table: the review says so, and a copy waits, for a time, and can be stopped.
        [Fact]
        public async Task A_target_that_is_locked()
        {
            await ExecAsync("CREATE TABLE target (id int)");
            await using var other = _server.Root(_database);
            await other.OpenAsync();
            await new MySqlCommand("LOCK TABLES target WRITE", other).ExecuteNonQueryAsync();
            using var stop = new CancellationTokenSource(1500);
            var source = new FakeTransferSource(OneNumber, [["1"], ["2"]]);
            await using var client = await ConnectAsync();
            var clock = Stopwatch.StartNew();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TransferWriter.Write(source, Append, _ => Task.CompletedTask, _ => Task.CompletedTask, stop.Token));

            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.4), TimeSpan.FromSeconds(6));
            Assert.Null(source.Asked);
            Assert.Equal($"Table {_database}.target is being changed right now. Try again when that is done.", (await Assert.ThrowsAsync<InvalidScriptException>(() => ReviewAsync(OneNumber, Append))).Message);
            await using (var waiting = await ConnectAsync())
            {
                ((MySqlTransferWriter)waiting.TransferWriter).LockWaitSeconds = 1;
                clock.Restart();
                Assert.Equal($"Table {_database}.target is being changed right now. Try again when that is done.", (await Assert.ThrowsAsync<InvalidScriptException>(() =>
                    waiting.TransferWriter.Write(new FakeTransferSource(OneNumber, [["1"]]), Append, _ => Task.CompletedTask, _ => Task.CompletedTask))).Message);
                Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
            }
            using var early = new CancellationTokenSource(500);
            clock.Restart();
            await using var second = await ConnectAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.TransferWriter.Review(OneNumber, Append, early.Token));
            Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(3));
        }

        [Fact]
        public async Task A_target_cannot_change_while_it_is_written()
        {
            await ExecAsync("CREATE TABLE target (v varchar(5))");
            await using var client = await ConnectAsync();

            await client.TransferWriter.Write(new FakeTransferSource(Table(Column("v", SharedType.Text())), [["ab"]]), Append, async _ =>
                Assert.Equal(1205, (await Assert.ThrowsAsync<MySqlException>(() => ExecAsync("SET SESSION lock_wait_timeout = 1; ALTER TABLE target MODIFY v varchar(1)"))).Number),
                _ => Task.CompletedTask);

            Assert.Equal(["ab"], await RowsAsync("SELECT v FROM target"));
        }

        [Fact]
        public async Task Stop_while_the_server_is_busy_with_the_rows()
        {
            await ExecAsync("CREATE TABLE target (id int); CREATE TRIGGER t BEFORE INSERT ON target FOR EACH ROW SET NEW.id = NEW.id + SLEEP(30)");
            using var stop = new CancellationTokenSource(1500);
            var clock = Stopwatch.StartNew();

            Assert.IsAssignableFrom<OperationCanceledException>((await CopyAsync(new FakeTransferSource(OneNumber, [["1"], ["2"]]), Append, stop.Token)).Error);

            // The checks of the database count too.
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.4), TimeSpan.FromSeconds(8));
        }

        // The server is there and says nothing: the user's Stop must not wait for it, and the source must be free.
        [Theory]
        [InlineData(TableCopyMode.Create, 1, 200_000)]
        [InlineData(TableCopyMode.Create, 150_000, 1_000_000)]
        [InlineData(TableCopyMode.Create, 3, 3)]
        [InlineData(TableCopyMode.Append, 150_000, 1_000_000)]
        public async Task Stop_while_the_server_does_not_answer(TableCopyMode mode, int stallAt, int count)
        {
            await ExecAsync("CREATE TABLE target (id int)");
            await using var proxy = new TcpProxy("127.0.0.1", _server.Port);
            using var stop = new CancellationTokenSource();
            var clock = new Stopwatch();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(count, i =>
            {
                if (i == stallAt)
                {
                    proxy.Stall();
                    clock.Start();
                }
                return Task.CompletedTask;
            }));
            var client = await ConnectAsync(port: proxy.Port);

            var copy = client.TransferWriter.Write(source, mode == TableCopyMode.Create ? Spec("made") : Append, _ => Task.CompletedTask, _ => Task.CompletedTask, stop.Token);
            var waiting = Stopwatch.StartNew();
            while (!clock.IsRunning)
            {
                // A copy that is over never gets to that row. Its error then ends the test, which would wait for ever.
                if (copy.IsCompleted)
                {
                    await copy;
                }
                Assert.True(!copy.IsCompleted && waiting.Elapsed < TooLong, "The copy never came to the row at which the server falls silent.");
                await Task.Delay(50);
            }
            await Task.Delay(1000);
            var stopping = Stopwatch.StartNew();
            stop.Cancel();
            // Who stops doesn't wait for the network.
            Assert.True(stopping.Elapsed < TimeSpan.FromSeconds(1), $"{stopping.Elapsed}");
            var error = await Record.ExceptionAsync(() => copy.WaitAsync(TooLong));
            Assert.False(source.IsReading);
            await client.DisposeAsync();

            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(16));
            if (mode == TableCopyMode.Create)
            {
                // It really is still there: nobody could tell the server.
                Assert.Matches(@"^The copy was stopped, but the server hasn't ended it yet\. If the unfinished table _mdbnavigator_[0-9a-f]{32} is still in \w+ later, you can drop it\.$", Assert.IsType<ChangesKeptException>(error).Message);
            }
            else
            {
                Assert.IsAssignableFrom<OperationCanceledException>(error);
            }
        }

        // An error of the source's while the server says nothing: to drop the table can't be waited for either.
        [Theory]
        [InlineData(TableCopyMode.Create)]
        [InlineData(TableCopyMode.Append)]
        public async Task An_error_while_the_server_does_not_answer_is_told_within_seconds(TableCopyMode mode)
        {
            await ExecAsync("CREATE TABLE target (id int)");
            await using var proxy = new TcpProxy("127.0.0.1", _server.Port);
            var client = await ConnectAsync(port: proxy.Port);
            var clock = new Stopwatch();
            var gone = new InvalidScriptException("The source is gone.");
            var source = new FakeTransferSource(OneNumber, NumbersAsync(3, i =>
            {
                if (i < 3)
                {
                    return Task.CompletedTask;
                }
                proxy.Stall();
                clock.Start();
                throw gone;
            }));

            var error = await Record.ExceptionAsync(() => client.TransferWriter.Write(source, mode == TableCopyMode.Create ? Spec("made") : Append, _ => Task.CompletedTask, _ => Task.CompletedTask).WaitAsync(TooLong));

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(16), $"{clock.Elapsed}");
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            if (mode == TableCopyMode.Create)
            {
                Assert.Matches(@"^The source is gone\. The copy was stopped, but the server hasn't ended it yet\. If the unfinished table _mdbnavigator_[0-9a-f]{32} is still in \w+ later, you can drop it\.$", Assert.IsType<ChangesKeptException>(error).Message);
            }
            else
            {
                Assert.Same(gone, error);
            }
        }

        [Fact]
        public async Task A_review_of_a_server_that_does_not_answer_ends()
        {
            await using var proxy = new TcpProxy("127.0.0.1", _server.Port);
            var client = await ConnectAsync(port: proxy.Port);
            ((MySqlTransferWriter)client.TransferWriter).ReviewPatience = TimeSpan.FromSeconds(2);
            proxy.Stall();

            Assert.Equal("The target server didn't answer in 2 seconds.", (await Assert.ThrowsAsync<InvalidScriptException>(() => client.TransferWriter.Review(OneNumber, Spec("t")).WaitAsync(TooLong))).Message);
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        }

        // The KILL QUERY of a Stop comes over a second connection. One that is slow to connect must not reach whoever has the copy's
        // session next.
        [Fact]
        public async Task A_late_stop_hits_nobody_else()
        {
            await ExecAsync("CREATE TABLE target (id int); CREATE TRIGGER t BEFORE INSERT ON target FOR EACH ROW SET NEW.id = NEW.id + SLEEP(3)");
            await using var proxy = new TcpProxy("127.0.0.1", _server.Port);
            using var stop = new CancellationTokenSource(1000);
            await using (var client = await ConnectAsync(port: proxy.Port))
            {
                proxy.WaitBeforeConnecting = TimeSpan.FromSeconds(5);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TransferWriter.Write(new FakeTransferSource(OneNumber, [["1"]]), Append, _ => Task.CompletedTask, _ => Task.CompletedTask, stop.Token));
            }
            proxy.WaitBeforeConnecting = TimeSpan.Zero;
            await using var next = await ConnectAsync(port: proxy.Port);
            for (var i = 0; i < 8; i++)
            {
                await using var command = new MySqlCommand("SELECT SLEEP(1)", ((MySqlClient)next).Connection);
                // 1 when it was ended early.
                Assert.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture));
            }
            Assert.Empty(await RowsAsync("SELECT * FROM target"));
        }

        // ---- Connections that break ----

        [Fact]
        public async Task A_connection_that_the_server_ends_says_which_one()
        {
            var source = new FakeTransferSource(OneNumber, NumbersAsync(3_000_000, async i =>
            {
                if (i == 100_000)
                {
                    var session = await _server.TextAsync("", $"SELECT ID FROM information_schema.PROCESSLIST WHERE DB = '{_database}' AND ID <> CONNECTION_ID() ORDER BY ID DESC LIMIT 1");
                    await _server.ExecAsync("", $"KILL {session}");
                }
            }));

            Assert.Equal("The connection to the target server broke during the copy.", (await CopyAsync(source, Spec("made"))).Refusal);
        }

        [Theory]
        [InlineData(TableCopyMode.Create, false)]
        [InlineData(TableCopyMode.Create, true)]
        [InlineData(TableCopyMode.Append, false)]
        [InlineData(TableCopyMode.Append, true)]
        public async Task A_connection_that_breaks_at_any_moment_leaves_all_rows_or_none_and_the_answer_is_true(TableCopyMode mode, bool deliver)
        {
            var (saved, failed, unknown) = (0, 0, 0);
            for (var moment = 1; moment < 60; moment++)
            {
                await ExecAsync($"DROP TABLE IF EXISTS broken; {(mode == TableCopyMode.Append ? "CREATE TABLE broken (id int)" : "")}");
                // What the app does to clean up needs a connection that works.
                using var proxy = new MySqlBreakingProxy("127.0.0.1", _server.Port, deliver, staysBroken: false);
                await using var client = await ConnectAsync(port: proxy.Port);
                proxy.Arm(moment);

                var error = await Record.ExceptionAsync(() => client.TransferWriter.Write(new FakeTransferSource(Table(Column("id", SharedType.Int32, key: 1)), NumbersAsync(100)), Spec("broken", mode), _ => Task.CompletedTask, _ => Task.CompletedTask));

                var tables = await RowsAsync("SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME <> 'neighbour'");
                var rows = tables.Contains("broken") ? (await RowsAsync("SELECT id FROM broken")).Count : -1;
                Assert.DoesNotContain(tables, table => table != "broken");
                if (error is null)
                {
                    saved++;
                    Assert.Equal(100, rows);
                }
                else if (error is ChangesKeptException)
                {
                    unknown++;
                    Assert.Equal($"The target server didn't confirm that it saved the copy, so it isn't known whether it did. Look at broken in {_database}: either all 100 rows were added, or none.", error.Message);
                    // The server can still be busy with the COMMIT that it got.
                    for (var i = 0; i < 50 && rows != (deliver ? 100 : 0); i++)
                    {
                        await Task.Delay(100);
                        rows = (await RowsAsync("SELECT id FROM broken")).Count;
                    }
                    Assert.Equal(deliver ? 100 : 0, rows);
                }
                else
                {
                    failed++;
                    Assert.Equal("The connection to the target server broke during the copy.", Assert.IsType<InvalidScriptException>(error).Message);
                    Assert.Equal(mode == TableCopyMode.Create ? -1 : 0, rows);
                }
                if (!proxy.HasBroken)
                {
                    break;
                }
            }
            // Where a new table gets its name, the app can find out what became of it.
            Assert.True(saved > 0 && failed > 5 && (mode == TableCopyMode.Create ? unknown == 0 : unknown > 0), $"{saved} saved, {failed} failed, {unknown} unknown");
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlTransferWriterTestsOnMySql : MySqlTransferWriterTests
    {
        public MySqlTransferWriterTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlTransferWriterTestsOnMariaDb : MySqlTransferWriterTests
    {
        public MySqlTransferWriterTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
