using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MDBNavigator.API.Tests
{
    // Oracle's writing half of a copy between database types, directly against the fixture's server, with rows from a source of the test's own (FakeTransferSource).
    // Written once, run against Oracle Free and XE. Each test has a schema of its own. Every copy goes through CopyAsync, which looks at the whole schema before and
    // after: a copy that fails leaves nothing, and none changes another table. Every rule by itself is in the provider's unit tests (OracleTransferSqlTests).
    public abstract class OracleTransferWriterTests : IAsyncLifetime
    {
        private readonly OracleServerFixture _fixture;
        private OracleTestSchema _schema = null!;
        private OracleClient _client = null!;

        protected OracleTransferWriterTests(OracleServerFixture fixture) => _fixture = fixture;

        private bool Has23 => _client.Server.Major >= 23;

        public async Task InitializeAsync()
        {
            _schema = await OracleTestSchema.CreateAsync(_fixture);
            await _schema.ExecAsync("CREATE TABLE neighbour (id NUMBER PRIMARY KEY, v VARCHAR2(10))", "INSERT INTO neighbour SELECT level, 'a' FROM dual CONNECT BY level <= 2");
            _client = await _schema.ClientAsync();
        }

        public async Task DisposeAsync()
        {
            await _client.DisposeAsync();
            await _schema.DisposeAsync();
        }

        // ---- Helpers ----

        private Task ExecAsync(params string[] statements) => _schema.ExecAsync(statements);

        // The driver can't add rows there, so the review has to say it, before a table is made.
        [Fact]
        public async Task A_schema_with_two_hyphens_in_its_name_is_refused_in_the_review()
        {
            var name = $"{_schema.User}--X";
            await _schema.AsSystemAsync($"CREATE USER \"{name}\" IDENTIFIED BY \"{OracleTestSchema.Password}\"");
            try
            {
                await using var client = await _schema.ClientAsync(schema: name);

                var review = await client.TransferWriter.Review(Table(Column("ID", SharedType.Int32)), new TableCopySpec { SourceSchema = "dbo", SourceTable = "source", TargetSchema = name, TargetTable = "T", Mode = TableCopyMode.Create });

                Assert.Equal("The schema name has two hyphens in a row (--), and Oracle's driver can't add rows then.", review.Blocker);
            }
            finally
            {
                await _schema.AsSystemAsync($"DROP USER \"{name}\" CASCADE");
            }
        }

        // A table's rows in shared texts, as the reading half gives them.
        private async Task<List<string?[]>> StoredAsync(string table)
        {
            await using var client = await _schema.ClientAsync();
            await using var source = await client.TransferReader.Open(_schema.User, table);
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(source.Table.Columns))
            {
                rows.Add(row);
            }
            return [.. rows.OrderBy(row => decimal.TryParse(row[0], CultureInfo.InvariantCulture, out var number) ? number : 0)];
        }

        private static SharedColumn Column(string name, SharedType type, int? key = null, bool nullable = true, bool numbered = false)
            => new() { Name = name, Type = type, SourceType = "its type", IsNullable = nullable && key is null, KeyPosition = key, IsNumbered = numbered };

        private static SharedTable Table(params SharedColumn[] columns) => new() { Schema = "dbo", Name = "source", Columns = columns, EstimatedRows = 7 };

        private TableCopySpec Spec(string table, TableCopyMode mode = TableCopyMode.Create) => new()
        {
            SourceSchema = "dbo", SourceTable = "source", TargetSchema = _schema.User, TargetTable = table, Mode = mode
        };

        private TableCopySpec Append => Spec("TARGET", TableCopyMode.Append);

        private sealed record Outcome(TableCopyResult? Result, Exception? Error, IReadOnlyList<long> Progress, TableCopyStarted? Started)
        {
            public TableCopyResult Completed => Result ?? throw new Xunit.Sdk.XunitException($"The copy failed: {Error}");
            // The text for the user of a copy that was refused or failed.
            public string Refusal => Error switch
            {
                TransferValueException value => value.MessageWithValue,
                InvalidScriptException or DatabaseObjectNotFoundException when Error is not ChangesKeptException => Error.Message,
                _ => throw new Xunit.Sdk.XunitException($"Not the expected kind of outcome: {Error?.ToString() ?? "completed"}")
            };
        }

        private async Task<Outcome> CopyAsync(ITableTransferSource source, TableCopySpec spec, CancellationToken ct = default, Func<long, Task>? onProgress = null, OracleClient? into = null)
        {
            var (before, others) = (await _schema.StateAsync(), await _schema.StateAsync(spec.TargetTable));
            var progress = new List<long>();
            TableCopyStarted? startedWith = null;
            Outcome outcome;
            try
            {
                var result = await (into ?? _client).TransferWriter.Write(source, spec, started =>
                {
                    startedWith = started;
                    return Task.CompletedTask;
                }, rows =>
                {
                    progress.Add(rows);
                    return onProgress?.Invoke(rows) ?? Task.CompletedTask;
                }, ct).WaitAsync(TimeSpan.FromSeconds(60));
                outcome = new Outcome(result, null, progress, startedWith);
            }
            catch (Exception ex)
            {
                outcome = new Outcome(null, ex, progress, startedWith);
            }

            Assert.False(source is FakeTransferSource { IsReading: true }, "The writer still read from the source.");
            Assert.Equal(others, await _schema.StateAsync(spec.TargetTable));
            if (outcome.Error is not null and not ChangesKeptException)
            {
                // Whatever went wrong: nothing was written, and no table was made, also not under another name.
                Assert.Equal(before, await _schema.StateAsync());
            }
            return outcome;
        }

        private Task<TransferReview> ReviewAsync(SharedTable table, TableCopySpec spec) => _client.TransferWriter.Review(table, spec);

        private async Task<long> CopiedAsync(SharedTable table, TableCopySpec spec, params string?[][] rows) => (await CopyAsync(new FakeTransferSource(table, rows), spec)).Completed.RowsCopied;

        private static async IAsyncEnumerable<string?[]> NumbersAsync(int count, Func<int, Task>? before = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var i = 1; i <= count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await (before?.Invoke(i) ?? Task.CompletedTask);
                yield return [SharedValue.FromInteger(i)];
            }
        }

        private static readonly SharedTable OneNumber = Table(Column("ID", SharedType.Int32));

        // ---- A new table ----

        private static readonly SharedTable AllTypes = Table(
            Column("ID", SharedType.Int32, key: 1), Column("bo", SharedType.Boolean), Column("i2", SharedType.Int16), Column("i4", SharedType.Int32), Column("i8", SharedType.Int64),
            Column("de", SharedType.Decimal()), Column("d5", SharedType.Decimal(5, 2)), Column("d38", SharedType.Decimal(38, 10)), Column("d50", SharedType.Decimal(50, 20)),
            Column("f4", SharedType.Float32), Column("f8", SharedType.Float64),
            Column("te", SharedType.Text()), Column("t0", SharedType.Text(0)), Column("t5", SharedType.Text(5)), Column("t4000", SharedType.Text(4000)), Column("t4001", SharedType.Text(4001)),
            Column("by", SharedType.Binary()), Column("b3", SharedType.Binary(3)), Column("b2001", SharedType.Binary(2001)),
            Column("da", SharedType.Date), Column("ti", SharedType.Time(7)), Column("t_0", SharedType.Time(0)), Column("dt", SharedType.DateTime(7)), Column("dt3", SharedType.DateTime(3)),
            Column("ins", SharedType.Instant(7)), Column("uu", SharedType.Uuid), Column("js", SharedType.Json));

        // The largest and the smallest, the empty values, the ones that are easily changed, NULLs.
        private static readonly string?[][] AllValues =
        [
            ["1", "true", "32767", "2147483647", "9223372036854775807",
                new string('9', 38), "999.99", new string('9', 28) + ".9999999999", new string('9', 20) + "." + new string('9', 18),
                "3.4028235E+38", "1.7976931348623157E+308",
                "a'b\\c :p \U0001F600 漢字 ж\t\r\n\u0001\u0000 end  ", "", "ab\U0001F600\U0001F600 ", new string('x', 4000), new string('漢', 4001),
                "00FF005C5C6E0A27", "0A0B00", "00",
                "9999-12-31", "23:59:59.9999999", "23:59:59", "9999-12-31 23:59:59.9999999", "9999-12-31 23:59:59.999", "9999-12-31 23:59:59.9999999+00:00", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "{\"b\":1,\"a\":[1.5,null,\"ü\"]}"],
            ["2", "false", "-32768", "-2147483648", "-9223372036854775808",
                "-0.00000000000000000000000000000000000001", "-999.99", "-0.0000000001", "-0.00000000000000000001",
                "-3.4028235E+38", "-1.7976931348623157E+308",
                "NULL", null, "     ", "' || v", "&x",
                "FF", "FF", "AB",
                "0001-01-01", "00:00:00", "00:00:00", "0001-01-01 00:00:00", "0001-01-01 00:00:00.001", "0001-01-01 14:00:00+14:00", "00000000-0000-0000-0000-000000000000", "[]"],
            ["3", "true", "0", "0", "0", "0", "0", "0", "0", "1.1754944E-38", "2.2250738585072014E-308", " ", null, " a", "a ", "%_", "5C", "00", "00",
                "2024-02-29", "00:00:00.0000001", "12:00:00", "2026-01-02 03:04:05.1", "2026-01-02 03:04:05.12", "2026-10-25 02:30:00.1234567-11:30", "ffffffff-ffff-ffff-ffff-ffffffffffff", "{}"],
            ["4", "false", "-1", "-1", "-1", "0.0000000001", "0.1", "1", "1.5", "0.1", "0.1", new string('ж', 200_000) + "\\'", null, "漢漢漢漢漢", new string('é', 2000), "a\u0301", string.Concat(Enumerable.Repeat("00275C22FF", 40_000)), "FFFFFF", string.Concat(Enumerable.Repeat("AB", 2001)),
                "1582-10-15", "01:02:03.04", "01:02:03", "1582-10-04 01:02:03", "1899-12-31 00:00:00", "1752-12-31 00:00:00+05:30", "01234567-89ab-cdef-8123-456789abcdef", "{\"long\":\"" + new string('k', 40_000) + "\"}"],
            ["5", .. new string?[26]]
        ];

        [Fact]
        public async Task Every_shared_type_arrives_as_it_was_in_a_new_table()
        {
            Assert.All(AllValues, row => Assert.All(row.Zip(AllTypes.Columns), value => Assert.True(value.First is null || SharedValue.Read(value.Second.Type, value.First).Text == value.First, $"{value.Second.Type}: {value.First}")));

            var outcome = await CopyAsync(new FakeTransferSource(AllTypes, AllValues), Spec("all_types"));

            Assert.Equal(AllValues.Length, outcome.Completed.RowsCopied);
            // An empty text is NULL, 21 has a number for true and false, and a DATE has a time of day.
            string? Kept(string? text, int i) => text switch
            {
                null or "" => null,
                _ when i == 1 && !Has23 => text == "true" ? "1" : "0",
                _ when AllTypes.Columns[i].Type.Kind == SharedTypeKind.Date => text + " 00:00:00",
                _ => text
            };
            // With the column's name, for the message.
            string Cell(string? text, int i) => $"{AllTypes.Columns[i].Name}: {text ?? "NULL"}";
            Assert.Equal(AllValues.SelectMany(row => row.Select((text, i) => Cell(Kept(text, i), i))), (await StoredAsync("all_types")).SelectMany(row => row.Select(Cell)));
            var types = (await ReviewAsync(AllTypes, Spec("other"))).Columns.Select(column => column.TargetType!).ToList();
            Assert.Equal(["NUMBER(10)", Has23 ? "BOOLEAN" : "NUMBER(1)", "NUMBER(5)", "NUMBER(10)", "NUMBER(19)", "NUMBER", "NUMBER(5,2)", "NUMBER(38,10)", "NUMBER", "BINARY_FLOAT", "BINARY_DOUBLE",
                "CLOB", "VARCHAR2(1 CHAR)", "VARCHAR2(5 CHAR)", "VARCHAR2(4000 CHAR)", "CLOB", "BLOB", "RAW(3)", "BLOB", "DATE", "VARCHAR2(16 CHAR)", "VARCHAR2(8 CHAR)", "TIMESTAMP(7)", "TIMESTAMP(3)", "TIMESTAMP(7) WITH TIME ZONE", "VARCHAR2(36 CHAR)", "JSON"], types);
        }

        // What a new table keeps in another way, which the review says.
        [Fact]
        public async Task What_changes_in_a_new_table_is_what_the_review_says()
        {
            var table = Table(Column("ID", SharedType.Int32, key: 1), Column("te", SharedType.Text(5)), Column("lo", SharedType.Text()), Column("ra", SharedType.Binary(5)), Column("bl", SharedType.Binary()), Column("js", SharedType.Json), Column("f8", SharedType.Float64));

            var outcome = await CopyAsync(new FakeTransferSource(table, ["1", "", "", "", "", "{\"b\" : 1.50, \"a\":1E+2}", "-0"], ["2", " ", " ", "00", "00", " null ", "5E-324"]), Spec("changed"));

            Assert.Equal((IEnumerable<string?[]>)[["1", null, null, null, "", "{\"b\":1.5,\"a\":100}", "0"], ["2", " ", " ", "00", "00", "null", "5E-324"]], await StoredAsync("changed"));
            Assert.Equal((string[])[
                "The names stay as they are in the source. In Oracle one with small letters needs double quotes in every statement: \"id\", not id.",
                "Column te: An empty text becomes NULL: Oracle makes no difference between the two.",
                "Column lo: An empty text becomes NULL: Oracle makes no difference between the two.",
                "Column ra: An empty value becomes NULL: Oracle makes no difference between the two.",
                "Column js: JSON is kept by its value, not character by character: Oracle drops blanks, and zeros that say nothing (1.50 is 1.5).",
                "Column f8: A negative zero (-0) is stored as 0.",
                "Said by the rows."], outcome.Completed.Notes);
        }

        private async Task<string> DefinitionAsync(string table) => string.Join('\n', [.. await _schema.ColumnsAsync(table),
            .. await _schema.LinesAsync($"SELECT constraint_type, search_condition_vc, status FROM user_constraints WHERE table_name = '{table}' ORDER BY 1, 2"),
            .. await _schema.LinesAsync($"SELECT position, column_name FROM user_cons_columns JOIN user_constraints USING (constraint_name) WHERE user_constraints.table_name = '{table}' AND constraint_type = 'P' ORDER BY 1"),
            .. await _schema.LinesAsync($"SELECT column_name, generation_type, REGEXP_REPLACE(identity_options, 'START WITH: [0-9]+') FROM user_tab_identity_cols WHERE table_name = '{table}'")]);

        [Fact]
        public async Task The_reviews_script_makes_the_same_table_as_the_copy()
        {
            var table = Table([.. AllTypes.Columns.Skip(1), Column("line\n- -no", SharedType.Int64, key: 2, numbered: true), Column("Order Id", SharedType.Text(20), key: 1), Column("n", SharedType.Int32, nullable: false)]);

            Assert.Equal(1, await CopiedAsync(table, Spec("copied"), [.. AllValues[2].Skip(1), "5", "x", "1"]));
            var statement = (await ReviewAsync(table, Spec("by_script"))).CreateTable!;
            await _schema.RunScriptAsync(statement);

            var made = await DefinitionAsync("copied");
            Assert.Equal(made, await DefinitionAsync("by_script"));
            Assert.Contains("1|Order Id\n2|line\n- -no", made);
            Assert.StartsWith("CREATE TABLE \"by_script\" (\n    \"bo\" ", statement);
            Assert.EndsWith("    \"line\n- -no\" NUMBER(19) GENERATED BY DEFAULT AS IDENTITY,\n    \"Order Id\" VARCHAR2(20 CHAR) NOT NULL,\n    \"n\" NUMBER(10) NOT NULL,\n    PRIMARY KEY (\"Order Id\", \"line\n- -no\")\n);", statement);
        }

        [Fact]
        public async Task Names_are_kept_as_they_are()
        {
            var longest = new string('x', 128);
            var table = Table(Column("id.x", SharedType.Int32, key: 1), Column("a'b", SharedType.Int32), Column(" c", SharedType.Int32), Column("select", SharedType.Int32), Column("x:y\\z\r\n@p ?", SharedType.Int32),
                Column("é", SharedType.Int32), Column("E", SharedType.Int32), Column("e", SharedType.Int32), Column(longest, SharedType.Int32));

            foreach (var name in new[] { "a.b]c 'd' `f` \\ @x ", "/* a", new string('漢', 42), "TABLE" })
            {
                Assert.Equal(1, await CopiedAsync(table, Spec(name), ["1", "2", "3", "4", "5", "6", "7", "8", "9"]));
                Assert.Equal(1, await CopiedAsync(table, Spec(name, TableCopyMode.Append), ["2", "2", "3", "4", "5", "6", "7", "8", "9"]));
                Assert.Equal((string?[])["1", "2", "3", "4", "5", "6", "7", "8", "9"], (await StoredAsync(name))[0]);
            }
        }

        [Fact]
        public async Task What_speaks_against_a_new_table_is_in_the_review_and_nothing_is_read()
        {
            await ExecAsync("CREATE VIEW a_view AS SELECT 1 AS x FROM dual", "CREATE SEQUENCE a_sequence");
            var table = Table(Column("ID", SharedType.Int32, key: 1));
            async Task<string?> BlockerAsync(SharedTable source, string target)
            {
                var blocker = (await ReviewAsync(source, Spec(target))).Blocker;
                var rows = new FakeTransferSource(source, [["1"]]);
                var outcome = await CopyAsync(rows, Spec(target));
                Assert.Equal(blocker, outcome.Refusal);
                Assert.Null(outcome.Started);
                Assert.Null(rows.Asked);
                return blocker;
            }

            foreach (var taken in new[] { "NEIGHBOUR", "A_VIEW", "A_SEQUENCE" })
            {
                Assert.Contains($"{taken} already exists in {_schema.User}", await BlockerAsync(table, taken));
            }
            Assert.Null((await ReviewAsync(table, Spec("neighbour"))).Blocker);
            Assert.Contains("too long", await BlockerAsync(table, new string('x', 129)));
            Assert.Contains("too long", await BlockerAsync(Table(Column(new string('漢', 43), SharedType.Int32)), "T"));
            Assert.Contains("double quote", await BlockerAsync(table, "a\"b"));
            Assert.Contains("double quote", await BlockerAsync(Table(Column("a\"b", SharedType.Int32)), "T"));
            Assert.Equal("No column of the table can be copied.", await BlockerAsync(Table(), "T"));
            Assert.Equal("A table can have at most 1,000 columns in Oracle, and this one has 1,001.", await BlockerAsync(Table([.. Enumerable.Range(0, 1001).Select(i => Column($"C{i}", SharedType.Int16))]), "T"));
            // The server refuses it also in double quotes.
            Assert.NotNull(await BlockerAsync(Table(Column("ROWID", SharedType.Int32)), "T"));
            Assert.NotNull(await Record.ExceptionAsync(() => ExecAsync("CREATE TABLE t (\"ROWID\" NUMBER)")));
            await ExecAsync("CREATE TABLE t (\"rowid\" NUMBER, \"LEVEL\" NUMBER, \"ROWNUM\" NUMBER, \"ORA_ROWSCN\" NUMBER)");
        }

        [Fact]
        public async Task A_table_as_wide_as_it_can_be()
        {
            var table = Table([.. Enumerable.Range(0, 1000).Select(i => Column($"C{i}", i == 0 ? SharedType.Int32 : i % 2 == 0 ? SharedType.Text(200) : SharedType.DateTime(3), key: i == 0 ? 1 : null))]);
            var rows = Enumerable.Range(1, 100).Select(row => Enumerable.Range(0, 1000).Select(i => i == 0 ? $"{row}" : i % 3 == 0 ? null : i % 2 == 0 ? $"text {i}" : "2026-01-02 03:04:05.12").ToArray()).ToArray();

            Assert.Equal(100, await CopiedAsync(table, Spec("WIDE"), rows));
            Assert.Equal(rows, await StoredAsync("WIDE"));
        }

        [Fact]
        public async Task A_key_that_the_server_cannot_make_is_left_out_and_the_rest_is_copied()
        {
            async Task<string?> LostAsync(int columns, SharedType type, string value = "11")
            {
                var table = Table([.. Enumerable.Range(1, columns).Select(i => Column($"K{i}", type, key: i))]);
                var review = await ReviewAsync(table, Spec("KEYED"));
                var lost = review.Remarks.SingleOrDefault(remark => remark.Weight == TransferRemarkWeight.Loss)?.Text;
                Assert.Equal(1, await CopiedAsync(table, Spec("KEYED"), Enumerable.Repeat(value, columns).ToArray()));
                Assert.Equal(lost is null ? $"{columns}" : "0", await _schema.LineAsync("SELECT COUNT(*) FROM user_cons_columns JOIN user_constraints USING (constraint_name) WHERE user_constraints.table_name = 'KEYED' AND constraint_type = 'P'"));
                Assert.Equal("N", await _schema.LineAsync("SELECT nullable FROM user_tab_columns WHERE table_name = 'KEYED' AND column_id = 1"));
                await ExecAsync("DROP TABLE keyed PURGE");
                return lost;
            }

            Assert.Equal("The new table gets no primary key: column K1 of the key is CLOB, which Oracle doesn't take in a key.", await LostAsync(1, SharedType.Text()));
            Assert.Equal("The new table gets no primary key: column K1 of the key is BLOB, which Oracle doesn't take in a key.", await LostAsync(2, SharedType.Binary()));
            Assert.Equal("The new table gets no primary key: column K1 of the key is JSON, which Oracle doesn't take in a key.", await LostAsync(1, SharedType.Json, "{}"));
            Assert.Equal("The new table gets no primary key: column K1 of the key is TIMESTAMP(0) WITH TIME ZONE, which Oracle doesn't take in a key.", await LostAsync(1, SharedType.Instant(0), "2026-01-02 03:04:05+00:00"));
            Assert.Equal("The new table gets no primary key: its values can take 8,004 bytes, and Oracle's keys end at 6,398.", await LostAsync(2, SharedType.Text(1000)));
            Assert.Equal("The new table gets no primary key: it has 33 columns, and Oracle's keys end at 32.", await LostAsync(33, SharedType.Int32));
            Assert.Null(await LostAsync(1, SharedType.Text(4000)));
            Assert.Null(await LostAsync(32, SharedType.Int64));
            Assert.Null(await LostAsync(2, SharedType.Text(798)));
            Assert.Null(await LostAsync(1, SharedType.Boolean, "true"));
            Assert.Null(await LostAsync(1, SharedType.DateTime(7), "2026-01-02 03:04:05"));
        }

        // ---- Numbering ----

        [Theory]
        [InlineData("Int32", "1001", "1", "1000", "7")]
        [InlineData("Int32", "1", "-5")]
        [InlineData("Int32", "1")]
        [InlineData("Int64", "9223372036854775807", "9223372036854775806")]
        [InlineData("Decimal", "100000000000000000000", "99999999999999999999")]
        public async Task A_new_table_goes_on_numbering_after_the_copied_rows(string type, string next, params string[] copied)
        {
            var table = Table(Column("ID", type switch { "Int32" => SharedType.Int32, "Int64" => SharedType.Int64, _ => SharedType.Decimal(38, 0) }, key: 1, numbered: true), Column("V", SharedType.Int32));

            Assert.Equal(copied.Length, await CopiedAsync(table, Spec("N"), [.. copied.Select(id => new string?[] { id, "1" })]));
            await ExecAsync("INSERT INTO n (v) VALUES (2)");

            Assert.Equal(next, await _schema.LineAsync("SELECT TO_CHAR(id) FROM n WHERE v = 2"));
        }

        [Fact]
        public async Task The_highest_number_can_be_beyond_what_the_server_counts()
        {
            var table = Table(Column("ID", SharedType.Decimal(38, 0), key: 1, numbered: true), Column("V", SharedType.Int32));

            var outcome = await CopyAsync(new FakeTransferSource(table, [new string('9', 38), "1"]), Spec("N"));
            await ExecAsync("INSERT INTO n (v) VALUES (2)");

            Assert.Contains("The highest number of ID is beyond what Oracle numbers by itself, so new rows get the numbers from 1. Give the column other numbers before you add rows.", outcome.Completed.Notes);
            Assert.Equal("1", await _schema.LineAsync("SELECT TO_CHAR(id) FROM n WHERE v = 2"));
        }

        [Fact]
        public async Task What_cannot_be_an_identity_is_a_plain_number_with_its_values()
        {
            var table = Table(Column("ID", SharedType.Int32, key: 1, numbered: true), Column("other", SharedType.Int32, nullable: false, numbered: true), Column("maybe", SharedType.Int32, numbered: true));

            var review = await ReviewAsync(table, Spec("N"));
            Assert.Equal(1, await CopiedAsync(table, Spec("N"), ["5", "7", null]));

            Assert.Equal(["Fact: Oracle numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands.",
                "Loss: The new column is a plain number, and Oracle won't number new rows by itself: it numbers only one column of a table, and that is ID.",
                "Loss: The new column is a plain number, and Oracle won't number new rows by itself: it numbers only columns that take no NULL."],
                review.Columns.Select(column => $"{column.Remarks[0].Weight}: {column.Remarks[0].Text}"));
            Assert.Equal("ID", await _schema.LineAsync("SELECT column_name FROM user_tab_identity_cols WHERE table_name = 'N'"));
        }

        [Fact]
        public async Task Numbers_for_an_identity_column_are_kept_and_the_next_number_moves_past_them()
        {
            await ExecAsync("CREATE TABLE target (id NUMBER(10) GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, v NUMBER)", "INSERT INTO target (v) VALUES (1)");
            var table = Table(Column("id", SharedType.Int32, key: 1, numbered: true), Column("v", SharedType.Int32));

            Assert.Equal(2, await CopiedAsync(table, Append, ["50", "2"], ["7", "3"]));
            await ExecAsync("INSERT INTO target (v) VALUES (4)");

            Assert.Equal("1:1,7:3,50:2,51:4", await _schema.LineAsync("SELECT id || ':' || v FROM target ORDER BY id"));
        }

        // ---- Values that don't fit ----

        private static SharedType TypeOf(string kind, int length = 0) => kind switch
        {
            "Int64" => SharedType.Int64, "Decimal" => SharedType.Decimal(), "Float64" => SharedType.Float64, "Float32" => SharedType.Float32, "DateTime" => SharedType.DateTime(7), "Instant" => SharedType.Instant(7),
            "Date" => SharedType.Date, "Json" => SharedType.Json, "Binary" => SharedType.Binary(), "Boolean" => SharedType.Boolean, _ => length == 0 ? SharedType.Text() : SharedType.Text(length)
        };

        public static TheoryData<string, int, string, string, string> RefusedByANewTable => new()
        {
            { "Decimal", 0, new string('9', 41), "NUMBER", "NUMBER keeps about 38 digits, and the value has more" },
            { "Decimal", 0, "1" + new string('0', 126), "NUMBER", "it is too large for NUMBER" },
            { "Decimal", 0, "0." + new string('0', 130) + "1", "NUMBER", "it is too close to 0 for NUMBER" },
            { "Text", 4000, new string('ü', 2001), "VARCHAR2(4000 CHAR)", "it has 4,002 bytes, and VARCHAR2(4000 CHAR) has room for 4,000" },
            { "DateTime", 0, "1582-10-10 00:00:00", "TIMESTAMP(7)", "the calendar has no such day: 4 October 1582 was followed by the 15th" },
            { "Date", 0, "1582-10-05", "DATE", "the calendar has no such day: 4 October 1582 was followed by the 15th" },
            { "Instant", 0, "2026-01-01 00:00:00-13:00", "TIMESTAMP(7) WITH TIME ZONE", "an offset must be between -12:59 and +14:00" },
            { "Json", 0, "{\"a\":1,\"a\":2}", "JSON", "a name comes twice in an object of it, which Oracle's JSON doesn't take" },
            { "Json", 0, "[1E+400]", "JSON", "a number in it has more digits than Oracle's JSON keeps (about 38), or is too large or too close to 0 for it" }
        };

        [Theory]
        [MemberData(nameof(RefusedByANewTable))]
        public async Task A_value_that_the_new_column_cannot_hold_stops_the_copy(string kind, int length, string value, string type, string problem)
        {
            var shared = TypeOf(kind, length);
            Assert.Equal(value, SharedValue.Read(shared, value).Text);
            var table = Table(Column("ID", SharedType.Int32, key: 1), Column("V", shared));

            var outcome = await CopyAsync(new FakeTransferSource(table, [["7", null], ["8", value], ["9", null]]), Spec("REFUSED"));

            var review = await ReviewAsync(table, Spec("REFUSED"));
            Assert.Equal(type, review.Columns[1].TargetType);
            Assert.NotNull(review.Columns[1].StopsIf);
            var error = Assert.IsType<TransferValueException>(outcome.Error);
            Assert.Equal($"Row 2, column V: {problem}.", error.Message);
            Assert.StartsWith($"The row with ID = 8, column V: {problem}. The value is \"", error.MessageWithValue);
        }

        // Any number comes back as the same one, and any moment.
        [Fact]
        public async Task Numbers_at_random_come_back_as_they_were()
        {
            var random = new Random(221);
            var rows = Enumerable.Range(1, 20_000).Select(id =>
            {
                double d;
                float f;
                do { d = BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue)); } while (!double.IsFinite(d));
                do { f = BitConverter.Int32BitsToSingle(random.Next(int.MinValue, int.MaxValue)); } while (!float.IsFinite(f));
                // From 1583, and a day before the end.
                var ticks = random.NextInt64(new DateTime(1583, 1, 1).Ticks, DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay);
                var digits = string.Concat(Enumerable.Range(0, random.Next(1, 38)).Select(_ => (char)('0' + random.Next(10))));
                return new string?[] { SharedValue.FromInteger(id), SharedValue.FromDouble(d), SharedValue.FromSingle(f), SharedValue.FromDouble(random.Next(-100_000, 100_000) / 100.0),
                    SharedValue.FromDateTime(new DateTime(ticks)), SharedValue.FromInstant(new DateTimeOffset(ticks, TimeSpan.FromMinutes(random.Next(-600, 600)))),
                    SharedValue.Read(SharedType.Decimal(), (random.Next(2) == 0 ? "-" : "") + digits.Insert(random.Next(1, digits.Length + 1), ".") + "0").Text };
            }).ToArray();
            var table = Table(Column("ID", SharedType.Int32, key: 1), Column("D", SharedType.Float64), Column("F", SharedType.Float32), Column("S", SharedType.Float64), Column("T", SharedType.DateTime(7)), Column("I", SharedType.Instant(7)), Column("N", SharedType.Decimal()));

            Assert.Equal(rows.Length, (await CopyAsync(new FakeTransferSource(table, rows), Spec("NUMBERS"))).Completed.RowsCopied);
            Assert.Equal(rows, await StoredAsync("NUMBERS"));
        }

        // ---- An existing table ----

        [Fact]
        public async Task Rows_are_added_to_columns_of_other_types()
        {
            await ExecAsync("""
                CREATE TABLE target (id NUMBER PRIMARY KEY, bo NUMBER(3), i2 BINARY_FLOAT, i4 FLOAT(20), i8 BINARY_DOUBLE, d5 VARCHAR2(20), f8 NUMBER(10,3), f4 NUMBER, f4d BINARY_DOUBLE, te NVARCHAR2(20), t5 CHAR(8 CHAR),
                  da TIMESTAMP, dt DATE, ins TIMESTAMP(2) WITH LOCAL TIME ZONE, in2 TIMESTAMP(3), uu CHAR(36), js CLOB, tn NUMBER(5), tf BINARY_FLOAT, td DATE, tz TIMESTAMP WITH TIME ZONE, iv INTERVAL DAY TO SECOND(1), iy INTERVAL YEAR TO MONTH,
                  tj JSON, by1 RAW(2), xm XMLTYPE, added NUMBER DEFAULT 42 NOT NULL, twice AS (id * 2), al NUMBER GENERATED ALWAYS AS IDENTITY)
                """, "INSERT INTO target (id) VALUES (-1)");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("bo", SharedType.Boolean), Column("i2", SharedType.Int16), Column("i4", SharedType.Int32), Column("i8", SharedType.Int64), Column("d5", SharedType.Decimal(5, 2)),
                Column("f8", SharedType.Float64), Column("f4", SharedType.Float32), Column("f4d", SharedType.Float32), Column("te", SharedType.Text()), Column("t5", SharedType.Text(5)), Column("da", SharedType.Date), Column("dt", SharedType.DateTime(6)),
                Column("ins", SharedType.Instant(6)), Column("in2", SharedType.Instant(6)), Column("uu", SharedType.Uuid), Column("js", SharedType.Json), Column("tn", SharedType.Text()), Column("tf", SharedType.Text()), Column("td", SharedType.Text()), Column("tz", SharedType.Text()),
                Column("iv", SharedType.Text()), Column("iy", SharedType.Text()), Column("tj", SharedType.Text()), Column("by1", SharedType.Binary()), Column("only here", SharedType.Int32), Column("TWICE", SharedType.Int32), Column("al", SharedType.Int32));
            var source = new FakeTransferSource(table,
                ["1", "true", "255", "1", "9007199254740992", "999.99", "1E+06", "0.1", "0.1", "привет  ", "ab", "1753-01-01", "2026-12-23 13:45:00", "2026-12-23 13:45:07.12+02:00", "2026-02-01 00:30:00.125+02:00", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "{ \"ж\": 1 }",
                    "-5", "0.1", "2026-01-02 03:04:05", "2026-01-02 03:04:05.1+05:30", "-5 01:02:03.5", "+1-06", "{\"a\":1}", "0A00", "1", "2", "3"],
                ["2", .. new string?[27]]);

            var outcome = await CopyAsync(source, Append);

            Assert.Equal(2, outcome.Completed.RowsCopied);
            Assert.Equal(["only here"], outcome.Completed.SkippedColumns);
            Assert.Equal(["only here"], outcome.Started!.SkippedColumns);
            Assert.Contains("Column TWICE: Not copied: Oracle computes the target's column itself.", outcome.Completed.Notes);
            Assert.Contains("Column al: Not copied: Oracle numbers the target's column itself (GENERATED ALWAYS), so the new rows have other numbers than in the source.", outcome.Completed.Notes);
            // Values that aren't written aren't read either.
            Assert.DoesNotContain(source.Asked!, column => column.Name is "only here" or "TWICE" or "al");
            var rows = await StoredAsync("TARGET");
            Assert.Equal((string?[])["1", "1", "255", "1", "9007199254740992", "999.99", "1000000", "0.1", "0.10000000149011612", "привет  ", "ab", "1753-01-01 00:00:00", "2026-12-23 13:45:00", "2026-12-23 11:45:07.12+00:00", "2026-01-31 22:30:00.125",
                "6f9619ff-8b86-d011-b42d-00c04fc964ff", "{ \"ж\": 1 }", "-5", "0.1", "2026-01-02 03:04:05", "2026-01-02 03:04:05.1+05:30", "-05 01:02:03.5", "+01-06", "{\"a\":1}", "0A00", null, "42", "2", "2"], rows[1]);
            Assert.Equal((string?[])["2", .. new string?[25], "42", "4", "3"], rows[2]);
        }

        public static TheoryData<string, string, string, string> RefusedByAnExistingColumn => new()
        {
            { "Int64", "NUMBER(5)", "100000", "it has more digits than NUMBER(5) keeps" },
            { "Int64", "NUMBER(5,-2)", "150", "NUMBER(5,-2) keeps only multiples of 100" },
            { "Int64", "BINARY_DOUBLE", "9007199254740993", "BINARY_DOUBLE keeps about 16 significant digits, and the value has more" },
            { "Int64", "FLOAT(10)", "98765", "FLOAT(10) keeps 4 digits, and the value has more" },
            { "Decimal", "NUMBER(5)", "1.5", "NUMBER(5) keeps no decimal places, and the value has some" },
            { "Float64", "NUMBER", "NaN", "NUMBER has no NaN and no infinite number" },
            { "Float64", "NUMBER", "1E+200", "it is too large for NUMBER" },
            { "Float64", "BINARY_FLOAT", "0.123456789", "BINARY_FLOAT keeps about 7 significant digits, and the value has more" },
            { "DateTime", "DATE", "2026-12-23 13:45:07.1", "DATE keeps whole seconds, and the value has a fraction of a second" },
            { "DateTime", "TIMESTAMP(3)", "2026-12-23 13:45:07.1234", "TIMESTAMP(3) keeps 3 digits of a second, and the value has more" },
            { "Instant", "TIMESTAMP(3) WITH LOCAL TIME ZONE", "2026-12-23 13:45:07.1234+02:00", "TIMESTAMP(3) WITH LOCAL TIME ZONE keeps 3 digits of a second, and the value has more" },
            { "Text", "VARCHAR2(3 CHAR)", "abcd", "it has 4 characters, more than VARCHAR2(3 CHAR) has room for" },
            { "Text", "VARCHAR2(3)", "жж", "it has 4 bytes, and VARCHAR2(3 BYTE) has room for 3" },
            { "Text", "NVARCHAR2(3)", "\U0001F600\U0001F600", "it has 4 characters, more than NVARCHAR2(3) has room for" },
            { "Text", "CHAR(3)", "a ", "CHAR keeps no blanks at the end of a text" },
            { "Text", "NUMBER", "007", "the text isn't written exactly as a value of the target's type NUMBER is" },
            { "Text", "DATE", "23.12.2026", "the text isn't written exactly as a value of the target's type DATE is" },
            { "Text", "JSON", "{a:1}", "it isn't JSON" },
            { "Text", "INTERVAL DAY TO SECOND", "5 days", "days and a time are written +005 04:03:02, with more digits of the second after a point" },
            { "Binary", "RAW(2)", "0A0B0C", "it has 3 bytes, more than RAW(2) has room for" },
            // Only the server knows this one.
            { "Text", "INTERVAL DAY(1) TO SECOND", "50 00:00:00", "ORA-01873" }
        };

        [Theory]
        [MemberData(nameof(RefusedByAnExistingColumn))]
        public async Task A_value_that_an_existing_column_cannot_hold_stops_the_copy(string kind, string target, string value, string problem)
        {
            await ExecAsync($"CREATE TABLE target (id NUMBER, v {target})", "INSERT INTO target VALUES (0, NULL)");
            var table = Table(Column("ID", SharedType.Int32, key: 1), Column("V", TypeOf(kind)));

            // Not the last row, so what only the server sees is found after its row is gone.
            var outcome = await CopyAsync(new FakeTransferSource(table, [["1", null], ["2", value], ["3", null]]), Append);

            Assert.NotNull((await ReviewAsync(table, Append)).Columns[1].StopsIf);
            Assert.Contains(problem, outcome.Refusal);
            if (!problem.StartsWith("ORA-", StringComparison.Ordinal))
            {
                var error = Assert.IsType<TransferValueException>(outcome.Error);
                Assert.StartsWith($"Row 2, column V: {problem}", error.Message);
                Assert.StartsWith("The row with ID = 2, column V: ", error.MessageWithValue);
                Assert.EndsWith($". The value is \"{value}\".", error.MessageWithValue);
            }
        }

        [Fact]
        public async Task A_NULL_or_an_empty_text_for_a_column_that_takes_none_stops_the_copy()
        {
            await ExecAsync("CREATE TABLE target (id NUMBER NOT NULL, v VARCHAR2(5 CHAR) DEFAULT 'x' NOT NULL)");
            var table = Table(Column("ID", SharedType.Int32, key: 1), Column("V", SharedType.Text(5)));

            Assert.Equal("a text is empty, which is NULL to Oracle, or if a value is NULL", (await ReviewAsync(table, Append)).Columns[1].StopsIf);
            Assert.Equal("The row with ID = 2, column V: the target's column takes no NULL.", (await CopyAsync(new FakeTransferSource(table, [["1", "a"], ["2", null]]), Append)).Refusal);
            Assert.Equal("The row with ID = 2, column V: it is empty, which is NULL to Oracle, and the target's column takes no NULL. The value is \"\".", (await CopyAsync(new FakeTransferSource(table, [["1", "a"], ["2", ""]]), Append)).Refusal);
        }

        [Fact]
        public async Task What_speaks_against_an_existing_table_is_in_the_review()
        {
            await ExecAsync("CREATE TABLE target (id NUMBER NOT NULL, needed NUMBER NOT NULL, bytes RAW(10))", "CREATE VIEW a_view AS SELECT id FROM target", "CREATE TABLE numbered (id NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, v NUMBER)",
                "CREATE TABLE points (id NUMBER REFERENCES numbered)");

            var review = await ReviewAsync(Table(Column("id", SharedType.Int32), Column("bytes", SharedType.Text())), Append);
            Assert.Null(review.CreateTable);
            Assert.Equal("Column NEEDED of the target takes no NULL and has no default, and no column of the source goes into it.", review.Blocker);
            Assert.Equal(new TransferRemark(TransferRemarkWeight.Blocks, "Its values can't go into the target's column, which is RAW(10)."), Assert.Single(review.Columns[1].Remarks));

            var numbered = Table(Column("ID", SharedType.Int32, key: 1, numbered: true), Column("V", SharedType.Int32));
            var outcome = await CopyAsync(new FakeTransferSource(numbered, [["1", "1"]]), Spec("NUMBERED", TableCopyMode.Append));
            Assert.Equal($"NUMBERED numbers ID itself (GENERATED ALWAYS), so the new rows would have other numbers than in the source, and foreign keys point to them. Change the column to GENERATED BY DEFAULT first.", outcome.Refusal);
            Assert.Equal(outcome.Refusal, (await ReviewAsync(numbered, Spec("NUMBERED", TableCopyMode.Append))).Blocker);
            foreach (var none in new[] { "A_VIEW", "target", "NONE" })
            {
                await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ReviewAsync(numbered, Spec(none, TableCopyMode.Append)));
            }
        }

        // ---- All or nothing ----

        [Theory]
        [InlineData("id NUMBER PRIMARY KEY", "ORA-00001")]
        [InlineData("id NUMBER CHECK (id < 2900)", "ORA-02290")]
        [InlineData("id NUMBER CONSTRAINT late CHECK (id < 2900) DEFERRABLE INITIALLY DEFERRED", "ORA-02290")]
        public async Task A_rule_of_the_table_that_one_row_breaks_undoes_all(string column, string problem)
        {
            await ExecAsync($"CREATE TABLE target ({column})", "INSERT INTO target VALUES (1)");

            // The second piece of rows has the one that fails.
            var outcome = await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(3000, i => Task.CompletedTask).Skip(column.Contains("PRIMARY") ? 0 : 1)), Append);

            Assert.Contains(problem, outcome.Refusal);
        }

        [Fact]
        public async Task A_trigger_of_the_table_runs_and_its_error_undoes_all()
        {
            await ExecAsync("CREATE TABLE target (id NUMBER)", "CREATE TRIGGER target_add BEFORE INSERT ON target FOR EACH ROW BEGIN IF :new.id = 2500 THEN RAISE_APPLICATION_ERROR(-20001, 'not this one'); END IF; :new.id := -:new.id; END;");

            Assert.Contains("ORA-20001: not this one", (await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(3000)), Append)).Refusal);
            var outcome = await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(3)), Append);

            Assert.Contains("The target has triggers. Those for new rows run, and may change the copied rows or other tables.", outcome.Completed.Notes);
            Assert.Equal("-3,-2,-1", await _schema.LineAsync("SELECT id FROM target ORDER BY id"));
        }

        [Theory]
        [InlineData(TableCopyMode.Create)]
        [InlineData(TableCopyMode.Append)]
        public async Task An_error_of_the_source_or_the_caller_is_passed_on_as_it_is(TableCopyMode mode)
        {
            await ExecAsync("CREATE TABLE target (id NUMBER)");
            var spec = mode == TableCopyMode.Create ? Spec("NEW") : Append;
            var mine = new InvalidOperationException("The source's.");

            Assert.Same(mine, (await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(5000, i => i == 4000 ? throw mine : Task.CompletedTask)), spec)).Error);
            Assert.Same(mine, (await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(5000)), spec, onProgress: rows => rows > 2500 ? throw mine : Task.CompletedTask)).Error);
        }

        [Fact]
        public async Task Progress_is_told_and_the_table_is_not_there_before_the_last_row_is()
        {
            var outcome = await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(5000, async i =>
            {
                if (i == 4999)
                {
                    Assert.Equal("0", await _schema.LineAsync("SELECT COUNT(*) FROM user_tables WHERE table_name = 'NEW'"));
                }
            })), Spec("NEW"));

            Assert.Equal(5000, outcome.Completed.RowsCopied);
            Assert.Equal(7, outcome.Started!.EstimatedRows);
            Assert.True(outcome.Progress.Count > 1 && outcome.Progress.SequenceEqual(outcome.Progress.Order()) && outcome.Progress[^1] == 5000, string.Join(", ", outcome.Progress));
        }

        // ---- Stop, and what breaks ----

        [Theory]
        [InlineData(TableCopyMode.Create)]
        [InlineData(TableCopyMode.Append)]
        public async Task Stop_ends_the_copy_and_leaves_nothing(TableCopyMode mode)
        {
            await ExecAsync("CREATE TABLE target (id NUMBER)");
            using var stop = new CancellationTokenSource();
            var clock = new Stopwatch();

            var outcome = await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(5_000_000)), mode == TableCopyMode.Create ? Spec("NEW") : Append, stop.Token, rows =>
            {
                if (rows > 10_000 && !clock.IsRunning)
                {
                    clock.Start();
                    stop.CancelAfter(20);
                }
                return Task.CompletedTask;
            });

            Assert.IsAssignableFrom<OperationCanceledException>(outcome.Error);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"Took {clock.Elapsed}.");
        }

        [Theory]
        [InlineData(TableCopyMode.Create, false)]
        [InlineData(TableCopyMode.Append, true)]
        public async Task A_connection_that_breaks_at_any_moment_leaves_all_rows_or_none_and_the_answer_is_true(TableCopyMode mode, bool deliver)
        {
            var (unknown, failed) = (0, 0);
            for (var piece = 1; ; piece++)
            {
                Assert.True(piece < 80, "The copy has too many round trips.");
                await ExecAsync("BEGIN FOR t IN (SELECT table_name FROM user_tables WHERE table_name <> 'NEIGHBOUR') LOOP EXECUTE IMMEDIATE 'DROP TABLE \"' || t.table_name || '\" PURGE'; END LOOP; END;");
                if (mode == TableCopyMode.Append)
                {
                    await ExecAsync("CREATE TABLE broken (id NUMBER)");
                }
                await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
                await using var client = await _schema.ClientAsync(proxy.Port);
                proxy.Arm(piece, deliver);

                var error = await Record.ExceptionAsync(() => client.TransferWriter.Write(new FakeTransferSource(OneNumber, NumbersAsync(100)), Spec("BROKEN", mode), _ => Task.CompletedTask, _ => Task.CompletedTask));

                var tables = await _schema.LinesAsync("SELECT table_name FROM user_tables WHERE table_name <> 'NEIGHBOUR'");
                var rows = tables.Contains("BROKEN") ? await _schema.LineAsync("SELECT COUNT(*) FROM broken") : "-";
                Assert.All(tables.Where(table => table != "BROKEN"), table => Assert.Contains(table, error!.Message));
                if (!proxy.HasBroken)
                {
                    Assert.Null(error);
                    Assert.Equal("100", rows);
                    break;
                }
                if (error is ChangesKeptException)
                {
                    unknown++;
                }
                else if (error is not null)
                {
                    failed++;
                    Assert.Contains("The connection to the target server broke", Assert.IsType<InvalidScriptException>(error).Message);
                    Assert.Equal(mode == TableCopyMode.Create ? "-" : "0", rows);
                }
                else
                {
                    Assert.Equal("100", rows);
                }
            }
            Assert.True(unknown > 0 && failed > 1, $"{unknown} unknown, {failed} failed");
        }

        [Fact]
        public async Task The_rights_a_copy_needs_are_in_the_review()
        {
            await using var other = await OracleTestSchema.CreateAsync(_fixture, "CREATE SESSION");
            await using var client = await other.ClientAsync();
            var spec = new TableCopySpec { SourceSchema = "dbo", SourceTable = "source", TargetSchema = other.User, TargetTable = "N", Mode = TableCopyMode.Create };

            var review = await client.TransferWriter.Review(Table(Column("id", SharedType.Int32, key: 1, numbered: true)), spec);

            Assert.Equal($"A copy into a new table in {other.User} needs the rights CREATE TABLE, CREATE SEQUENCE, which this user doesn't have.", review.Blocker);
            // And everything else that there is to say.
            Assert.Equal("NUMBER(10)", Assert.Single(review.Columns).TargetType);
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleTransferWriterTestsOnFree : OracleTransferWriterTests
    {
        public OracleTransferWriterTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleTransferWriterTestsOnXe : OracleTransferWriterTests
    {
        public OracleTransferWriterTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
