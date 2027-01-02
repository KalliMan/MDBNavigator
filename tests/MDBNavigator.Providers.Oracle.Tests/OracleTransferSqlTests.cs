using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // What a table of another database type becomes in Oracle, and which of its columns go into which existing ones. That the servers agree is in
    // OracleTransferWriterTests; here are also the versions and character sets that the tests have no server of.
    public class OracleTransferSqlTests
    {
        internal static readonly OracleSession Unicode = new(1, 2, "DB host1 inst1 PDB", "AL32UTF8");
        internal static readonly OracleSession Western = new(1, 2, "DB3 host3 inst3 PDB", "WE8MSWIN1252");

        internal static SharedColumn Column(string name, SharedType type, int? key = null, bool nullable = true, bool numbered = false)
            => new() { Name = name, Type = type, SourceType = "its type", IsNullable = nullable && key is null, KeyPosition = key, IsNumbered = numbered };

        private static SharedTable Table(params SharedColumn[] columns) => new() { Schema = "dbo", Name = "source", Columns = columns };

        private static OracleTransferPlan Create(SharedTable source, int version = 23, OracleSession? session = null, string table = "T", string? nameProblem = null)
            => OracleTransferSql.Create(source, table, nameProblem, session ?? Unicode, new OracleServerInfo(version));

        private static OracleTransferPlan Append(SharedTable source, params OracleCopyColumn[] columns) => OracleTransferSql.Append(source, Existing(columns));

        private static OracleCopyTable Existing(params OracleCopyColumn[] columns) => new("SHOP", "ITEMS", new OracleCopyTableRow { Temporary = "N", External = "NO", ReadOnly = "NO" }, columns, Unicode);

        private static OracleCopyColumn Target(string type, string name = "C", bool nullable = true, string? definition = null, string? identity = null, string? options = null, bool isVirtual = false)
            => OracleTableCopySqlTests.Column(name, type, definition, isVirtual, identity, options, isNullable: nullable);

        private static string[] Texts(IEnumerable<TransferRemark> remarks) => [.. remarks.Select(remark => $"{remark.Weight}: {remark.Text}")];

        // "Decimal(5,2)", "Text(40)", "Int32".
        internal static SharedType Shared(string text)
        {
            var parts = text.TrimEnd(')').Split('(');
            var numbers = parts.Length == 1 ? [] : parts[1].Split(',').Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
            return Enum.Parse<SharedTypeKind>(parts[0]) switch
            {
                SharedTypeKind.Boolean => SharedType.Boolean,
                SharedTypeKind.Int16 => SharedType.Int16,
                SharedTypeKind.Int32 => SharedType.Int32,
                SharedTypeKind.Int64 => SharedType.Int64,
                SharedTypeKind.Decimal => numbers.Length == 0 ? SharedType.Decimal() : SharedType.Decimal(numbers[0], numbers[1]),
                SharedTypeKind.Float32 => SharedType.Float32,
                SharedTypeKind.Float64 => SharedType.Float64,
                SharedTypeKind.Text => numbers.Length == 0 ? SharedType.Text() : SharedType.Text(numbers[0]),
                SharedTypeKind.Binary => numbers.Length == 0 ? SharedType.Binary() : SharedType.Binary(numbers[0]),
                SharedTypeKind.Date => SharedType.Date,
                SharedTypeKind.Time => SharedType.Time(numbers[0]),
                SharedTypeKind.DateTime => SharedType.DateTime(numbers[0]),
                SharedTypeKind.Instant => SharedType.Instant(numbers[0]),
                SharedTypeKind.Uuid => SharedType.Uuid,
                _ => SharedType.Json
            };
        }

        // ---- A new table ----

        private const string Empty = "Loss: An empty text becomes NULL: Oracle makes no difference between the two.";
        private const string NoBytes = "Loss: An empty value becomes NULL: Oracle makes no difference between the two.";
        private const string AsText = "Fact: The values are written as text.";
        private const string NoZero = "Fact: A negative zero (-0) is stored as 0.";
        private const string Calendar = "a date is from 5 to 14 October 1582, which Oracle's calendar leaves out";
        private const string JsonByValue = "Loss: JSON is kept by its value, not character by character: Oracle drops blanks, and zeros that say nothing (1.50 is 1.5).";
        private const string NoLimit = "a number has more digits than NUMBER keeps (about 38)";

        [Theory]
        [InlineData("Boolean", "BOOLEAN", null)]
        [InlineData("Int16", "NUMBER(5)", null)]
        [InlineData("Int32", "NUMBER(10)", null)]
        [InlineData("Int64", "NUMBER(19)", null)]
        [InlineData("Decimal(5,2)", "NUMBER(5,2)", null)]
        [InlineData("Decimal(38,38)", "NUMBER(38,38)", null)]
        [InlineData("Decimal(39,2)", "NUMBER", NoLimit, "Fact: Oracle has no NUMBER with a limit of more than 38 digits, so the new column has none.")]
        [InlineData("Decimal", "NUMBER", NoLimit)]
        [InlineData("Float32", "BINARY_FLOAT", null, NoZero)]
        [InlineData("Float64", "BINARY_DOUBLE", null, NoZero)]
        [InlineData("Text", "CLOB", null, Empty)]
        [InlineData("Text(0)", "VARCHAR2(1 CHAR)", null, Empty)]
        [InlineData("Text(1000)", "VARCHAR2(1000 CHAR)", null, Empty)]
        [InlineData("Text(1001)", "VARCHAR2(1001 CHAR)", "a text takes more than 4,000 bytes", Empty)]
        [InlineData("Text(4000)", "VARCHAR2(4000 CHAR)", "a text takes more than 4,000 bytes", Empty)]
        [InlineData("Text(4001)", "CLOB", null, "Loss: The limit of 4001 characters is not kept: VARCHAR2 has none above 4000.", Empty)]
        [InlineData("Binary", "BLOB", null)]
        [InlineData("Binary(0)", "RAW(1)", null, NoBytes)]
        [InlineData("Binary(2000)", "RAW(2000)", null, NoBytes)]
        [InlineData("Binary(2001)", "BLOB", null, "Loss: The limit of 2001 bytes is not kept: RAW has none above 2000.")]
        [InlineData("Date", "DATE", Calendar, "Fact: The time of day is 00:00:00.")]
        [InlineData("Time(0)", "VARCHAR2(8 CHAR)", null, AsText)]
        [InlineData("Time(7)", "VARCHAR2(16 CHAR)", null, AsText)]
        [InlineData("DateTime(0)", "TIMESTAMP(0)", Calendar)]
        [InlineData("DateTime(7)", "TIMESTAMP(7)", Calendar)]
        [InlineData("Instant(6)", "TIMESTAMP(6) WITH TIME ZONE", Calendar + ", or if an offset isn't between -12:59 and +14:00")]
        [InlineData("Uuid", "VARCHAR2(36 CHAR)", null, AsText)]
        [InlineData("Json", "JSON", "JSON has a name twice in an object, or a number that NUMBER can't keep", JsonByValue)]
        public void Each_shared_type_has_a_type_in_a_new_table(string shared, string expected, string? stopsIf, params string[] remarks)
        {
            var review = Create(Table(Column("C", Shared(shared)))).Review;

            var column = Assert.Single(review.Columns);
            Assert.Equal(("C", expected, stopsIf), (column.TargetName, column.TargetType, column.StopsIf));
            Assert.Equal(remarks, Texts(column.Remarks));
            Assert.Equal($"CREATE TABLE T (\n    C {expected}\n);", review.CreateTable);
            Assert.Empty(review.Remarks);
        }

        [Theory]
        [InlineData(21, "Boolean", "NUMBER(1)", "")]
        [InlineData(21, "Json", "JSON", "")]
        [InlineData(19, "Json", "CLOB", " CHECK (C IS JSON)")]
        public void An_older_server_has_fewer_types(int version, string shared, string expected, string check)
        {
            var review = Create(Table(Column("C", Shared(shared))), version).Review;

            Assert.Equal(expected, review.Columns[0].TargetType);
            Assert.Equal($"CREATE TABLE T (\n    C {expected}{check}\n);", review.CreateTable);
            Assert.Equal(check.Length > 0, review.Columns[0].StopsIf == "JSON is a single value and not an object or an array");
        }

        // A server's own character set that isn't Unicode: its national one has every character.
        [Theory]
        [InlineData("Text(2000)", "NVARCHAR2(2000)", "a text is longer than 2000, where an emoji counts as two")]
        [InlineData("Text(1000)", "NVARCHAR2(1000)", "a text is longer than 1000, where an emoji counts as two")]
        [InlineData("Text(2001)", "NCLOB", null)]
        [InlineData("Text", "NCLOB", null)]
        // ASCII in every set.
        [InlineData("Uuid", "VARCHAR2(36 CHAR)", null)]
        public void A_server_without_Unicode_gets_national_texts(string shared, string expected, string? stopsIf)
        {
            var column = Create(Table(Column("C", Shared(shared))), session: Western).Review.Columns[0];

            Assert.Equal((expected, stopsIf), (column.TargetType, column.StopsIf));
        }

        [Fact]
        public void The_statement_has_the_key_and_the_numbering()
        {
            var plan = Create(Table(Column("a\u00e4b", SharedType.Int32, key: 2), Column("NAME", SharedType.Text(40), nullable: false), Column("ID", SharedType.Int64, key: 1, numbered: true), Column("DATE", SharedType.Text())), table: "Items");

            const string columns = " (\n    \"a\u00e4b\" NUMBER(10) NOT NULL,\n    NAME VARCHAR2(40 CHAR) NOT NULL,\n    ID NUMBER(19) GENERATED BY DEFAULT AS IDENTITY,\n    \"DATE\" CLOB,\n    PRIMARY KEY (ID, \"a\u00e4b\")\n)";
            Assert.Equal("CREATE TABLE \"Items\"" + columns + ";", plan.Review.CreateTable);
            Assert.Equal("CREATE TABLE TMP" + columns, plan.CreateTable!("TMP"));
            Assert.Equal("ID", plan.Numbered!.Name);
            Assert.True(plan.HasKey);
            Assert.Equal(["Fact: The names stay as they are in the source. In Oracle one with small letters needs double quotes in every statement: \"id\", not id."], Texts(plan.Review.Remarks));
            Assert.Equal(["Fact: Oracle numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands."], Texts(plan.Review.Columns[2].Remarks));
            Assert.Equal("a text is empty, which is NULL to Oracle", plan.Review.Columns[1].StopsIf);
        }

        [Fact]
        public void Only_one_column_is_numbered()
        {
            var plan = Create(Table(Column("N", SharedType.Int32, nullable: false, numbered: true), Column("ID", SharedType.Int32, key: 1, numbered: true), Column("M", SharedType.Int32, numbered: true), Column("D", SharedType.Decimal(), nullable: false, numbered: true)));

            Assert.Equal("ID", plan.Numbered!.Name);
            const string plain = "Loss: The new column is a plain number, and Oracle won't number new rows by itself: ";
            Assert.Equal([plain + "it numbers only one column of a table, and that is ID."], Texts(plan.Review.Columns[0].Remarks));
            Assert.Equal([plain + "it numbers only columns that take no NULL."], Texts(plan.Review.Columns[2].Remarks));
            Assert.Equal([plain + "it doesn't number columns of type NUMBER here."], Texts(plan.Review.Columns[3].Remarks));
        }

        [Theory]
        [InlineData("Text(4000)", "Int32", null)]
        [InlineData("Text(4000)", "Binary(2000)", null)]
        [InlineData("Text(4000)", "Text(600)", "its values can take 6,404 bytes, and Oracle's keys end at 6,398")]
        [InlineData("Int32", "Text", "column K2 of the key is CLOB, which Oracle doesn't take in a key")]
        [InlineData("Instant(6)", "Int32", "column K1 of the key is TIMESTAMP(6) WITH TIME ZONE, which Oracle doesn't take in a key")]
        [InlineData("Json", "Int32", "column K1 of the key is JSON, which Oracle doesn't take in a key")]
        [InlineData("DateTime(7)", "Uuid", null)]
        public void A_key_that_the_server_cannot_make_is_left_out(string first, string second, string? problem)
        {
            var plan = Create(Table(Column("K1", Shared(first), key: 1), Column("K2", Shared(second), key: 2)));

            Assert.Equal(problem is null ? [] : [$"Loss: The new table gets no primary key: {problem}."], Texts(plan.Review.Remarks));
            Assert.Equal(problem is null, plan.HasKey);
            Assert.Equal(problem is null, plan.Review.CreateTable!.Contains("PRIMARY KEY"));
            // Its columns take no NULL all the same.
            Assert.Equal(2, plan.Review.CreateTable.Split(" NOT NULL").Length - 1);
        }

        [Fact]
        public void Thirty_two_columns_of_a_key_and_no_more()
        {
            SharedTable Keyed(int count) => Table([.. Enumerable.Range(1, count).Select(i => Column($"K{i}", SharedType.Int32, key: i))]);

            Assert.True(Create(Keyed(32)).HasKey);
            Assert.Equal(["Loss: The new table gets no primary key: it has 33 columns, and Oracle's keys end at 32."], Texts(Create(Keyed(33)).Review.Remarks));
        }

        [Fact]
        public void What_speaks_against_a_new_table()
        {
            var source = Table(Column("ID", SharedType.Int32));
            string? Column_(string name) => Create(Table(Column(name, SharedType.Int32))).Review.Blocker;
            const string bad = "name has a character that Oracle doesn't take in a name, such as a double quote, or none at all.";

            Assert.Equal("Taken.", Create(source, nameProblem: "Taken.").Review.Blocker);
            Assert.Equal("The table " + bad, Create(source, table: "a\"b").Review.Blocker);
            Assert.Equal("The table " + bad, Create(source, table: "").Review.Blocker);
            Assert.Equal("Column a\"b: The column " + bad, Column_("a\"b"));
            Assert.Equal("Column ROWID: Oracle has a ROWID in every table itself, so no column can have this name.", Column_("ROWID"));
            Assert.Null(Column_("rowid"));
            Assert.Null(Column_("LEVEL"));
            const string hyphens = "name has two hyphens in a row (--), and Oracle's driver can't add rows then.";
            Assert.Equal("Column a--b: The column " + hyphens, Column_("a--b"));
            Assert.Null(Create(source, table: "a--b").Review.Blocker);
            Assert.Equal("The table " + hyphens, OracleTransferSql.Append(source, Existing(Target("NUMBER", "ID")) with { Name = "a--b" }).Review.Blocker);
            Assert.Equal("Column a--b: The column " + hyphens, Append(Table(Column("a--b", SharedType.Int32)), Target("NUMBER", "a--b")).Review.Blocker);
            Assert.Null(Create(Table([.. Enumerable.Range(0, 1000).Select(i => Column($"C{i}", SharedType.Int32))])).Review.Blocker);
            Assert.Equal("A table can have at most 1,000 columns in Oracle, and this one has 1,001.", Create(Table([.. Enumerable.Range(0, 1001).Select(i => Column($"C{i}", SharedType.Int32))])).Review.Blocker);
            // The statement is there all the same, for the user to change.
            Assert.StartsWith("CREATE TABLE \"a\"\"b\" (", Create(source, table: "a\"b").Review.CreateTable);
        }

        // The review offers the statement to run, also beside a name that stops the copy.
        [Fact]
        public void No_name_ends_the_statement_of_the_review()
        {
            const string Evil = "a\" NUMBER); DROP TABLE victim; --";

            var script = Create(Table(Column(Evil, SharedType.Int32, key: 1), Column("n\n/\nDROP TABLE victim", SharedType.Int32), Column("J" + Evil, SharedType.Json)), version: 19, table: Evil).Review.CreateTable!;

            Assert.StartsWith("CREATE TABLE ", Assert.Single(OracleScriptSplitter.Split(script).Statements).Text);
            Assert.DoesNotContain("DROP", string.Join(' ', OracleUnit.Tokens(script).Where(token => !token.IsQuoted).Select(token => token.Text)));
        }

        // ---- An existing table ----

        private const string NoNaN = "a number is NaN or infinite";

        // "!": never.
        [Theory]
        // Numbers.
        [InlineData("Boolean", "NUMBER(1)", null)]
        [InlineData("Boolean", "NUMBER", null)]
        [InlineData("Boolean", "FLOAT(10)", null)]
        [InlineData("Boolean", "NUMBER(2,2)", "!")]
        [InlineData("Boolean", "BINARY_DOUBLE", "!")]
        [InlineData("Int16", "NUMBER(5)", null)]
        [InlineData("Int32", "NUMBER(9)", "a number has more than 9 digits before the point")]
        [InlineData("Int32", "NUMBER(12,2)", null)]
        [InlineData("Int32", "NUMBER(5,-2)", "a number isn't exactly one that NUMBER(5,-2) keeps")]
        [InlineData("Int64", "NUMBER", null)]
        [InlineData("Int64", "FLOAT(126)", null)]
        [InlineData("Int64", "FLOAT(10)", "a number has more digits than FLOAT(10) keeps (about 4)")]
        [InlineData("Decimal(10,2)", "NUMBER(10,2)", null)]
        [InlineData("Decimal(10,2)", "NUMBER(8,1)", "a number has more than 7 digits before the point or more than 1 after it")]
        [InlineData("Decimal(10,2)", "NUMBER(10)", "a number has more than 0 digits after the point")]
        [InlineData("Decimal(50,2)", "NUMBER", NoLimit)]
        [InlineData("Float32", "NUMBER", NoNaN, NoZero)]
        [InlineData("Float64", "NUMBER", "a number is NaN, infinite or outside NUMBER's range (1E-130 to 1E126)", NoZero)]
        [InlineData("Float64", "NUMBER(5,2)", NoNaN + ", or has more than 3 digits before the point or more than 2 after it", NoZero)]
        [InlineData("Float64", "BINARY_FLOAT", "a number is beyond BINARY_FLOAT or has more digits than it keeps (about 7)", NoZero)]
        [InlineData("Float32", "BINARY_DOUBLE", null, NoZero)]
        [InlineData("Int32", "BINARY_FLOAT", "a number has more digits than BINARY_FLOAT keeps (about 7)")]
        [InlineData("Int64", "BINARY_DOUBLE", "a number has more digits than BINARY_DOUBLE keeps (about 16)")]
        [InlineData("Int32", "BINARY_DOUBLE", null)]
        [InlineData("Int32", "BOOLEAN", "a number isn't 0 or 1")]
        [InlineData("Boolean", "BOOLEAN", null)]
        [InlineData("Text", "NUMBER(5)", "a text isn't exactly how a value of NUMBER(5) is written")]
        [InlineData("Uuid", "NUMBER", "!")]
        // Days and times.
        [InlineData("Date", "DATE", Calendar, "Fact: The time of day is 00:00:00.")]
        [InlineData("Date", "TIMESTAMP(6) WITH TIME ZONE", "!")]
        [InlineData("DateTime(7)", "DATE", "a time has a fraction of a second, or if " + Calendar)]
        [InlineData("DateTime(7)", "TIMESTAMP(3)", "a time has more than 3 digits of a second, or if " + Calendar)]
        [InlineData("DateTime(7)", "TIMESTAMP(6) WITH LOCAL TIME ZONE", "!")]
        [InlineData("Instant(0)", "TIMESTAMP(6)", Calendar, "Loss: The target's column keeps no offset: the times are stored in UTC.")]
        [InlineData("Instant(0)", "TIMESTAMP(6) WITH LOCAL TIME ZONE", Calendar, "Loss: Oracle keeps the moment, not the offset it was written in.")]
        [InlineData("Time(0)", "DATE", "!")]
        [InlineData("Time(0)", "INTERVAL DAY(2) TO SECOND(6)", "!")]
        [InlineData("Text", "INTERVAL DAY(2) TO SECOND(6)", "a text isn't written as Oracle writes INTERVAL DAY(2) TO SECOND(6), such as +05 04:03:02.5")]
        [InlineData("Text", "INTERVAL YEAR(2) TO MONTH", "a text isn't written as Oracle writes INTERVAL YEAR(2) TO MONTH, such as +01-06")]
        // Texts.
        [InlineData("Text(10)", "VARCHAR2(10 CHAR)", null, Empty)]
        [InlineData("Text(10)", "VARCHAR2(10 BYTE)", "a text takes more than 10 bytes", Empty)]
        [InlineData("Text", "VARCHAR2(5 CHAR)", "a text has more than 5 characters", Empty)]
        [InlineData("Text(5)", "NVARCHAR2(10)", null, Empty)]
        [InlineData("Text(5)", "CHAR(5 CHAR)", "a text ends with a blank, which the column can't tell from its own", "Fact: Oracle fills shorter texts up with blanks, because the target's column is CHAR(5 CHAR).", Empty)]
        [InlineData("Text", "LONG", null, Empty)]
        [InlineData("Json", "CLOB", null, "Fact: JSON is stored as text, character by character.")]
        [InlineData("Int32", "VARCHAR2(10 CHAR)", "a value has more than 10 characters", AsText)]
        [InlineData("Int32", "VARCHAR2(11 CHAR)", null, AsText)]
        [InlineData("Instant(7)", "VARCHAR2(33 CHAR)", null, AsText)]
        [InlineData("Uuid", "VARCHAR2(35 CHAR)", "a value has more than 35 characters", AsText)]
        [InlineData("Uuid", "RAW(16)", "!")]
        [InlineData("Binary", "CLOB", "!")]
        [InlineData("Text", "JSON", "a text isn't JSON, or if JSON has a name twice in an object, or a number that NUMBER can't keep", JsonByValue)]
        [InlineData("Text", "RAW(5)", "!")]
        // Bytes.
        [InlineData("Binary(5)", "RAW(5)", null, NoBytes)]
        [InlineData("Binary", "RAW(5)", "a value has more than 5 bytes", NoBytes)]
        [InlineData("Binary", "BLOB", null)]
        [InlineData("Binary", "LONG RAW", null, NoBytes)]
        [InlineData("Int32", "VECTOR", "!")]
        [InlineData("Text", "ROWID", "!")]
        public void Each_pair_has_its_rules(string shared, string target, string? stopsIf, params string[] remarks)
        {
            var column = Append(Table(Column("C", Shared(shared))), Target(target)).Review.Columns[0];

            Assert.Equal(stopsIf == "!" ? [$"Blocks: Its values can't go into the target's column, which is {Target(target).Edit.TypeText}."] : remarks, Texts(column.Remarks));
            Assert.Equal(stopsIf == "!" ? null : stopsIf, column.StopsIf);
        }

        [Fact]
        public void A_target_that_takes_no_NULL_stops_at_one()
        {
            var column = Append(Table(Column("C", SharedType.Text(5))), Target("VARCHAR2(5 CHAR)", nullable: false)).Review.Columns[0];

            Assert.Equal("a text is empty, which is NULL to Oracle, or if a value is NULL", column.StopsIf);
            Assert.Empty(column.Remarks);
        }

        [Fact]
        public void A_character_that_the_servers_set_lacks_stops_the_copy()
            => Assert.Equal("a text has more than 5 characters, or if a text has a character that the server's character set lacks (WE8MSWIN1252)", OracleTransferSql.Pair(Column("C", SharedType.Text()), Target("VARCHAR2(5 CHAR)"), Western).StopsIf);

        [Fact]
        public void Columns_find_each_other_by_name()
        {
            SharedColumn[] source = [Column("id", SharedType.Int32), Column("Name", SharedType.Text()), Column("NAME", SharedType.Text())];
            OracleCopyColumn[] target = [Target("NUMBER", "ID"), Target("CLOB", "NAME"), Target("CLOB", "x"), Target("CLOB", "X")];
            string? Match(string name) => OracleTransferSql.Match(name, source, target)?.Name;

            Assert.Equal("ID", Match("id"));
            Assert.Equal("NAME", Match("NAME"));
            // Two of the source's could be meant.
            Assert.Null(Match("Name"));
            Assert.Equal("x", OracleTransferSql.Match("x", [Column("x", SharedType.Int32)], target)?.Name);
        }

        [Fact]
        public void What_an_existing_table_does_itself_is_said()
        {
            var source = Table(Column("ID", SharedType.Int32), Column("V", SharedType.Int32), Column("GONE", SharedType.Int32), Column("N", SharedType.Int32), Column("S", SharedType.Int32));
            var target = Existing(Target("NUMBER", "ID", nullable: false, identity: "ALWAYS", options: "INCREMENT BY: 1"), Target("NUMBER", "V", isVirtual: true, definition: "1"), Target("NUMBER(10)", "N", nullable: false),
                Target("NUMBER(10)", "S", definition: "\"SHOP\".\"SQ\".\"NEXTVAL\""), Target("NUMBER", "NEEDED", nullable: false), Target("NUMBER", "FINE", nullable: false, definition: "1")) with
            {
                Triggers = [new OracleCopyTriggerRow { Name = "TR" }], Referenced = ["ID"]
            };

            var plan = OracleTransferSql.Append(source, target);

            Assert.Equal(["N", "S"], plan.Columns.Select(column => column.Target.Name));
            Assert.Equal(["Loss: Not copied: Oracle numbers the target's column itself (GENERATED ALWAYS), so the new rows have other numbers than in the source."], Texts(plan.Review.Columns[0].Remarks));
            Assert.Equal(["Loss: Not copied: Oracle computes the target's column itself."], Texts(plan.Review.Columns[1].Remarks));
            Assert.Equal(["GONE"], plan.Review.SkippedColumns);
            Assert.Equal("a value is NULL", plan.Review.Columns[3].StopsIf);
            Assert.Equal(["Loss: The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken."], Texts(plan.Review.Columns[4].Remarks));
            Assert.Equal(["Fact: The target has triggers. Those for new rows run, and may change the copied rows or other tables.",
                "Blocks: ITEMS numbers ID itself (GENERATED ALWAYS), so the new rows would have other numbers than in the source, and foreign keys point to them. Change the column to GENERATED BY DEFAULT first.",
                "Blocks: Column NEEDED of the target takes no NULL and has no default, and no column of the source goes into it."], Texts(plan.Review.Remarks));
            Assert.Null(plan.Review.CreateTable);
        }

        [Fact]
        public void A_table_that_takes_no_rows_is_refused()
        {
            var table = Existing(Target("NUMBER", "ID")) with { Info = new OracleCopyTableRow { Temporary = "N", External = "NO", ReadOnly = "YES" } };

            Assert.Equal("ITEMS is switched to read-only (ALTER TABLE ... READ ONLY), so no rows can be added to it.", OracleTransferSql.Append(Table(Column("ID", SharedType.Int32)), table).Review.Blocker);
        }
    }
}
