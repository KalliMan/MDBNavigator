using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;

namespace MDBNavigator.Providers.MySql.Tests
{
    // What a table of another database type becomes in MySQL and MariaDB, and which of its columns go into which existing ones. That the
    // servers agree is tested against real ones (API tests, MySqlTransferWriterTests).
    public class MySqlTransferSqlTests
    {
        internal static readonly MySqlServerInfo MySql = MySqlServerInfo.Parse("8.4.13");
        internal static readonly MySqlServerInfo MariaDb = MySqlServerInfo.Parse("11.8.10-MariaDB");
        private const long MaxPacket = 67_108_864;

        internal static SharedColumn Column(string name, SharedType type, int? key = null, bool nullable = true, bool numbered = false)
            => new() { Name = name, Type = type, SourceType = "its type", IsNullable = nullable && key is null, KeyPosition = key, IsNumbered = numbered };

        private static SharedTable Table(params SharedColumn[] columns) => new() { Schema = "dbo", Name = "source", Columns = columns };

        private static MySqlTransferPlan Create(SharedTable source, MySqlServerInfo? server = null, string table = "t", string schema = "shop", MySqlTransferPlace? place = null)
            => MySqlTransferSql.Create(source, schema, table, place ?? new MySqlTransferPlace("shop", true, null, MaxPacket), server ?? MySql);

        private static MySqlTransferPlan Append(SharedTable source, params MySqlCopyColumn[] columns) => Append(source, MySql, columns);

        private static MySqlTransferPlan Append(SharedTable source, MySqlServerInfo server, params MySqlCopyColumn[] columns)
            => MySqlTransferSql.Append(source, Existing(server, columns), MaxPacket);

        private static MySqlCopyTable Existing(MySqlServerInfo server, IReadOnlyList<MySqlCopyColumn> columns, string engine = "InnoDB", string transactions = "YES") => new()
        {
            Name = "t", Server = server, Definition = MySqlTableDefinition.Parse("CREATE TABLE `t` (`a` int)"), Columns = columns,
            Info = new MySqlCopyTableRow { Engine = engine, Transactions = transactions, Collation = "utf8mb4_0900_ai_ci" }
        };

        private static IEnumerable<string> Texts(IEnumerable<TransferRemark> remarks) => remarks.Select(remark => $"{remark.Weight}: {remark.Text}");

        // "Decimal(5,2)", "Text(40)", "Int32".
        internal static SharedType Shared(string text)
        {
            var (name, numbers) = Parts(text);
            return Enum.Parse<SharedTypeKind>(name) switch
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

        // "decimal(10,2) unsigned", "varchar(5)", "enum('a','b')", as the catalog has them.
        internal static MySqlCopyColumn Target(string type, bool nullable = true, string name = "c", string? set = null, MySqlServerInfo? server = null, string? line = null, bool hasDefault = false, string extra = "")
        {
            var dataType = type.Split('(', ' ')[0];
            var numbers = type.Contains('\'') ? [] : Parts(type.Split(')')[0]).Numbers;
            var isText = dataType.Contains("char") || dataType.Contains("text") || dataType is "enum" or "set";
            long? room = dataType switch
            {
                "tinytext" or "tinyblob" => 255, "text" or "blob" => 65_535, "mediumtext" or "mediumblob" => 16_777_215, "longtext" or "longblob" => uint.MaxValue,
                "char" or "varchar" or "binary" or "varbinary" => numbers[0], _ => null
            };
            return new MySqlCopyColumn(new MySqlEditColumnRow
            {
                Name = name, DataType = dataType, ColumnType = type, IsNullable = nullable, CharacterSet = isText ? set ?? "utf8mb4" : null, Extra = extra, ColumnDefault = hasDefault ? "1" : null,
                NumericScale = numbers.Length == 2 ? numbers[1] : dataType == "decimal" ? 0 : null, DateTimePrecision = dataType.Contains("time") ? numbers.FirstOrDefault() : null, MaxLength = room, OctetLength = room
            }, (server ?? MySql).IsMariaDb, line is null ? new MySqlColumnDefinition { Name = name } : MySqlTableDefinition.Parse($"CREATE TABLE `t` (\n  {line}\n)").Columns.Single());
        }

        private static (string Name, int[] Numbers) Parts(string text)
        {
            var parts = text.TrimEnd(')').Split('(');
            return (parts[0], parts.Length == 1 ? [] : [.. parts[1].Split(',').Select(part => int.Parse(part, CultureInfo.InvariantCulture))]);
        }

        // ---- A new table ----

        private const string Seventh = "Loss: MySQL keeps 6 digits of a second; a seventh is cut.";
        private const string NoOffset = "Loss: The target's column keeps no offset: the times are stored in UTC.";
        private const string Moment = "Loss: MySQL keeps the moment, not the offset it was written in.";
        private const string Json = "Loss: JSON is kept by its value, not character by character: json drops blanks and the order of the names, and when a name comes twice it keeps the last one. "
            + "It keeps a number as a whole number of 64 bits or as a double, so one with more than about 15 digits can change.";
        private const string DeepJson = "JSON has more than 100 levels or half of a surrogate pair in a text";
        private const string OtherUuid = "MariaDB doesn't take a UUID (with 8 to f as its 13th digit and 01 to 80 as its 17th and 18th)";
        private const string NoNaN = "a number is NaN or infinite";
        private const string Rounded = "Fact: MySQL rounds what it stores in double(10,3) to 3 decimal places itself. The column shows the same number, but a comparison can find that it is another one.";

        [Theory]
        [InlineData("Boolean", "tinyint(1)", null)]
        [InlineData("Int16", "smallint", null)]
        [InlineData("Int32", "int", null)]
        [InlineData("Int64", "bigint", null)]
        [InlineData("Decimal(5,2)", "decimal(5,2)", null)]
        [InlineData("Decimal(65,30)", "decimal(65,30)", null)]
        [InlineData("Decimal(10,10)", "decimal(10,10)", null)]
        [InlineData("Decimal(40,35)", "decimal(35,30)", "a number has more than 30 digits after the point", "Fact: A decimal has at most 65 digits in MySQL, and at most 30 of them after the point.")]
        [InlineData("Decimal(70,10)", "decimal(65,10)", "a number has more than 55 digits before the point", "Fact: A decimal has at most 65 digits in MySQL, and at most 30 of them after the point.")]
        [InlineData("Decimal", "decimal(65,30)", "a number has more than 35 digits before the point or more than 30 after it", "Fact: The source sets no limit to the digits. MySQL needs one: 35 before the point and 30 after it.")]
        [InlineData("Float32", "float", NoNaN)]
        [InlineData("Float64", "double", NoNaN)]
        [InlineData("Text", "longtext", null)]
        [InlineData("Text(0)", "varchar(1)", null)]
        [InlineData("Text(16382)", "varchar(16382)", null)]
        [InlineData("Text(16384)", "longtext", null, "Loss: The limit of 16384 characters is not kept: varchar has none above 16383.")]
        [InlineData("Binary", "longblob", null)]
        [InlineData("Binary(65532)", "varbinary(65532)", null)]
        [InlineData("Binary(65533)", "longblob", null, "Loss: The limit of 65533 bytes is not kept: varbinary has none above 65532.")]
        [InlineData("Date", "date", null)]
        [InlineData("Time(0)", "time", null)]
        [InlineData("Time(7)", "time(6)", null, Seventh)]
        [InlineData("DateTime(6)", "datetime(6)", null)]
        [InlineData("DateTime(7)", "datetime(6)", null, Seventh)]
        [InlineData("Instant(3)", "datetime(3)", null, NoOffset)]
        [InlineData("Instant(7)", "datetime(6)", null, NoOffset, Seventh)]
        [InlineData("Uuid", "char(36)", null, "Fact: The values are written as text.")]
        [InlineData("Json", "json", DeepJson, Json)]
        public void Each_shared_type_has_a_type_in_a_new_table(string shared, string expected, string? stopsIf, params string[] remarks)
        {
            var review = Create(Table(Column("c", Shared(shared)))).Review;

            var column = Assert.Single(review.Columns);
            Assert.Equal("c", column.TargetName);
            Assert.Equal(expected, column.TargetType);
            Assert.Equal(stopsIf, column.StopsIf);
            Assert.Equal(remarks, Texts(column.Remarks));
            Assert.Equal($"CREATE TABLE `t` (\n    `c` {expected}\n) ENGINE=InnoDB;", review.CreateTable);
            Assert.Null(review.Blocker);
        }

        [Theory]
        [InlineData("Uuid", "uuid", OtherUuid)]
        [InlineData("Float64", "double", NoNaN, "Fact: A negative zero (-0) is stored as 0.")]
        [InlineData("Json", "json", "JSON has more than 31 levels or half of a surrogate pair in a text", "Fact: JSON is stored as text, character by character.")]
        [InlineData("DateTime(7)", "datetime(6)", null, "Loss: MariaDB keeps 6 digits of a second; a seventh is cut.")]
        public void MariaDb_differs_in_these(string shared, string expected, string? stopsIf, params string[] remarks)
        {
            var column = Create(Table(Column("c", Shared(shared))), MariaDb).Review.Columns[0];

            Assert.Equal((expected, stopsIf), (column.TargetType, column.StopsIf));
            Assert.Equal(remarks, Texts(column.Remarks));
        }

        [Fact]
        public void The_statement_has_the_key_and_the_character_set_when_the_database_has_another()
        {
            var plan = Create(Table(Column("a`b", SharedType.Int32, key: 2), Column("Name", SharedType.Text(40), nullable: false), Column("k", SharedType.Int64, key: 1), Column("note", SharedType.Text())),
                place: new MySqlTransferPlace("shop", false, null, MaxPacket));

            const string columns = " (\n    `a``b` int NOT NULL,\n    `Name` varchar(40) NOT NULL,\n    `k` bigint NOT NULL,\n    `note` longtext,\n    PRIMARY KEY (`k`, `a``b`)\n) ENGINE=InnoDB DEFAULT CHARACTER SET utf8mb4;";
            Assert.Equal("CREATE TABLE `t`" + columns, plan.Review.CreateTable);
            Assert.Equal("CREATE TABLE `tmp`" + columns, plan.CreateTable!("tmp"));
            Assert.Equal(["The server takes at most 67,108,864 bytes in one statement (max_allowed_packet). A row that is longer stops the copy."], plan.Review.Notes());
        }

        [Theory]
        [InlineData("Int16", "smallint")]
        [InlineData("Int32", "int")]
        [InlineData("Int64", "bigint")]
        public void A_numbered_column_that_begins_the_key_becomes_an_auto_increment_one(string shared, string expected)
        {
            var plan = Create(Table(Column("a", SharedType.Int32, key: 2), Column("id", Shared(shared), key: 1, numbered: true)), MariaDb);

            Assert.Equal($"CREATE TABLE `t` (\n    `a` int NOT NULL,\n    `id` {expected} NOT NULL AUTO_INCREMENT,\n    PRIMARY KEY (`id`, `a`)\n) ENGINE=InnoDB;", plan.Review.CreateTable);
            Assert.Equal(expected, plan.Review.Columns[1].TargetType);
            Assert.Equal(["Fact: MariaDB numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands."], Texts(plan.Review.Columns[1].Remarks));
        }

        // Second in the key; not in it; no key; a key that the server can't make; a type that it doesn't number.
        [Theory]
        [InlineData("Int32", 2, "Int32", 1, "it numbers only a column that comes first in a key")]
        [InlineData("Int32", null, "Int32", 1, "it numbers only a column that comes first in a key")]
        [InlineData("Int32", null, "Int32", null, "it numbers only a column that comes first in a key")]
        [InlineData("Int32", 1, "Text", 2, "it numbers only a column that comes first in a key")]
        [InlineData("Decimal(20,0)", 1, "Int32", null, "it doesn't number columns of type decimal(20,0)")]
        public void A_column_that_cannot_be_an_auto_increment_one_is_a_plain_number(string shared, int? key, string other, int? otherKey, string why)
        {
            var plan = Create(Table(Column("id", Shared(shared), key: key, numbered: true), Column("o", Shared(other), key: otherKey)));

            Assert.DoesNotContain("AUTO_INCREMENT", plan.Review.CreateTable!, StringComparison.Ordinal);
            Assert.Equal([$"Loss: The new column is a plain number, and MySQL won't number new rows by itself: {why}."], Texts(plan.Review.Columns[0].Remarks));
        }

        // MariaDB's; an auto-increment column moves by itself.
        [Theory]
        [InlineData("`c` bigint(20) NOT NULL DEFAULT nextval(`shop`.`s`)", "", "Loss: The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken.")]
        [InlineData("`c` bigint(20) NOT NULL DEFAULT (nextval(`shop`.`s`) + 1)", "")]
        [InlineData("`c` bigint(20) NOT NULL AUTO_INCREMENT", "auto_increment")]
        public void A_sequence_that_numbers_the_target_is_said(string line, string extra, params string[] expected)
        {
            var review = Append(Table(Column("c", SharedType.Int64, nullable: false)), MariaDb, Target("bigint(20)", nullable: false, server: MariaDb, line: line, hasDefault: extra == "", extra: extra)).Review;

            Assert.Equal(expected, Texts(review.Columns[0].Remarks));
        }

        [Theory]
        [InlineData("Text(768)", null, null)]
        [InlineData("Text(769)", null, "its values can take 3,076 bytes, and MySQL's keys end at 3,072")]
        [InlineData("Text(767)", "Int32", null)]
        [InlineData("Text(768)", "Int32", "its values can take 3,076 bytes, and MySQL's keys end at 3,072")]
        [InlineData("Binary(3072)", null, null)]
        [InlineData("Binary(3073)", null, "its values can take 3,073 bytes, and MySQL's keys end at 3,072")]
        [InlineData("Int32", "Text", "column k2 of the key is longtext, which MySQL doesn't take in a key")]
        [InlineData("Json", null, "column k1 of the key is json, which MySQL doesn't take in a key")]
        public void A_key_that_the_server_cannot_make_is_left_out(string first, string? second, string? problem)
        {
            SharedColumn[] columns = [Column("k1", Shared(first), key: 1), .. second is null ? Array.Empty<SharedColumn>() : [Column("k2", Shared(second), key: 2)]];
            var review = Create(Table(columns)).Review;

            Assert.Equal(problem is null ? [] : [$"Loss: The new table gets no primary key: {problem}."], Texts(review.Remarks).Where(text => text.StartsWith("Loss")));
            Assert.Equal(problem is null, review.CreateTable!.Contains("PRIMARY KEY"));
            // Its columns take no NULL all the same.
            Assert.Equal(columns.Length, review.CreateTable.Split(" NOT NULL").Length - 1);
        }

        [Fact]
        public void Sixteen_columns_of_a_key_and_no_more()
        {
            SharedTable Keyed(int count) => Table([.. Enumerable.Range(1, count).Select(i => Column($"k{i}", SharedType.Int32, key: i))]);

            Assert.Empty(Create(Keyed(16)).Review.Remarks);
            Assert.Equal(["Loss: The new table gets no primary key: it has 17 columns, and MySQL's keys end at 16."], Texts(Create(Keyed(17)).Review.Remarks));
        }

        [Fact]
        public void What_can_be_the_same_in_a_key_is_said()
        {
            const string digit = "When two keys of the source differ only in the seventh digit of a second, the copy fails.";
            Assert.Contains(digit, Create(Table(Column("k", SharedType.DateTime(7), key: 1))).Review.Notes());
            Assert.DoesNotContain(digit, Create(Table(Column("k", SharedType.Int32, key: 1), Column("t", SharedType.DateTime(7)))).Review.Notes());

            const string text = "In a key MySQL compares texts by the table's collation, and some leave out the blanks at the end. When two keys of the source are the same there, as \"a\" and \"A\" often are, the copy fails.";
            Assert.Contains(text, Create(Table(Column("k", SharedType.Text(5), key: 1))).Review.Notes());
            Assert.DoesNotContain(text, Create(Table(Column("k", SharedType.Uuid, key: 1), Column("t", SharedType.Text(5)))).Review.Notes());
            // Without a key nothing is compared.
            Assert.DoesNotContain(text, Create(Table(Column("k", SharedType.Text(5000), key: 1))).Review.Notes());
        }

        // The longest gives way first, and one of the key never.
        [Fact]
        public void Limits_that_a_row_has_no_room_for_are_left_out()
        {
            var review = Create(Table(Column("k", SharedType.Text(700), key: 1), Column("a", SharedType.Text(8000)), Column("b", SharedType.Text(9000)), Column("c", SharedType.Binary(20_000)))).Review;

            Assert.Equal(["varchar(700)", "varchar(8000)", "longtext", "varbinary(20000)"], review.Columns.Select(column => column.TargetType));
            Assert.Equal(["Loss: The limit of 9000 characters is not kept: with it as varchar the table's rows would be longer than MySQL takes."], Texts(review.Columns[2].Remarks));
        }

        [Fact]
        public void What_speaks_against_a_new_table()
        {
            var source = Table(Column("id", SharedType.Int32));
            string? Blocker(string table) => Create(source, table: table).Review.Blocker;
            string? ColumnBlocker(string name) => Create(Table(Column(name, SharedType.Int32))).Review.Blocker;

            Assert.Equal("Taken.", Create(source, place: new MySqlTransferPlace("shop", true, "Taken.", MaxPacket)).Review.Blocker);
            Assert.Equal("For MySQL and MariaDB the schema is the database: the two must be the same.", Create(source, schema: "other").Review.Blocker);
            Assert.Null(Create(source, schema: "SHOP").Review.Blocker);
            Assert.Equal("The table name is longer than MySQL's limit of 64 characters.", Blocker(new string('a', 65)));
            Assert.Null(Blocker(new string('ж', 64)));
            Assert.Null(Blocker(new string('漢', 49) + "abcdef"));
            const string file = "The table name is too long for the name of its file, where MySQL writes most characters but letters and digits, such as - or 漢, as five.";
            Assert.Equal(file, Blocker(new string('漢', 49) + "abcdefg"));
            Assert.Null(ColumnBlocker(new string('漢', 64)));
            Assert.Equal("The table name has a character that MySQL doesn't take in a name, or none at all.", Blocker(""));
            Assert.Equal("The table name has a character that MySQL doesn't take in a name, or none at all.", Blocker("a" + (char)0));
            Assert.Equal("The table name ends with a blank, which MySQL doesn't take in a name.", Blocker("a\n"));
            Assert.Equal("The table name has a character that MySQL and MariaDB don't allow in names, such as an emoji.", Blocker("a\U0001F600"));
            Assert.Equal("Column Fts_doc_id: InnoDB, which stores the table, has a column of this name itself, so no other can have it.", ColumnBlocker("Fts_doc_id"));
            Assert.Null(Blocker("Fts_doc_id"));
            Assert.Equal("The column names a and A are the same name in shop.", Create(Table(Column("a", SharedType.Int32), Column("A", SharedType.Int32))).Review.Blocker);
            Assert.Null(Create(Table([.. Enumerable.Range(0, 1017).Select(i => Column($"c{i}", SharedType.Int32))])).Review.Blocker);
            Assert.Equal("A table can have at most 1,017 columns in MySQL, and this one has 1,018.", Create(Table([.. Enumerable.Range(0, 1018).Select(i => Column($"c{i}", SharedType.Int32))])).Review.Blocker);
            Assert.StartsWith("The columns are too many for one table of MySQL: with all of them a row can need ", Create(Table([.. Enumerable.Range(0, 1017).Select(i => Column($"c{i}", SharedType.Text()))])).Review.Blocker);
            // The statement is there all the same, for the user to change.
            Assert.StartsWith("CREATE TABLE `` (", Create(source, table: "").Review.CreateTable);
        }

        // ---- An existing table ----

        [Theory]
        // Numbers.
        [InlineData("Boolean", "tinyint(1)", null)]
        [InlineData("Boolean", "int", null)]
        [InlineData("Boolean", "bit(1)", null)]
        [InlineData("Boolean", "year", "!")]
        [InlineData("Boolean", "decimal(5,0)", "!")]
        [InlineData("Int64", "int", "a number is beyond int")]
        [InlineData("Int16", "bigint", null)]
        [InlineData("Int16", "int unsigned", "a number is beyond int unsigned")]
        [InlineData("Int32", "bit(1)", "a number isn't 0 or 1")]
        [InlineData("Int32", "bit(8)", "a number is beyond bit(8)")]
        [InlineData("Int16", "year", "a number isn't 0 or a year from 1901 to 2155")]
        [InlineData("Decimal(9,0)", "int", null)]
        [InlineData("Decimal(10,0)", "int", "a number is beyond int")]
        [InlineData("Decimal(30,0)", "bigint", "a number is beyond bigint")]
        [InlineData("Decimal(3,1)", "int", "a number isn't whole or is beyond int")]
        [InlineData("Decimal", "int", "a number isn't whole or is beyond int")]
        [InlineData("Float64", "int", "a number isn't whole or is beyond int", "Fact: A negative zero (-0) is stored as 0.")]
        [InlineData("Int32", "decimal(10,0)", null)]
        [InlineData("Int32", "decimal(10,2)", "a number has more than 8 digits before the point")]
        [InlineData("Decimal(10,3)", "decimal(10,2)", "a number has more than 2 digits after the point")]
        [InlineData("Decimal", "decimal(10,2)", "a number has more than 8 digits before the point or more than 2 after it")]
        [InlineData("Decimal(5,2)", "decimal(10,2) unsigned", "a number is negative")]
        [InlineData("Float32", "decimal(10,2)", NoNaN + ", or has more than 8 digits before the point or more than 2 after it", "Fact: A negative zero (-0) is stored as 0.")]
        [InlineData("Float64", "float", NoNaN + ", or if a number is beyond float or has more digits than float keeps (about 7)")]
        [InlineData("Float32", "double", NoNaN)]
        [InlineData("Float32", "double(10,3)", NoNaN + ", or if a number has more digits than double(10,3)", "Fact: A negative zero (-0) is stored as 0.", Rounded)]
        [InlineData("Decimal(5,2)", "double(10,3)", "a number has more digits than double(10,3)", Rounded)]
        [InlineData("Text", "double(10,3)", "a text isn't exactly how a value of double(10,3) is written", "Fact: A negative zero (-0) is stored as 0.", Rounded)]
        [InlineData("Text", "double", "a text isn't exactly how a value of double is written")]
        [InlineData("Int32", "float", "a number has more digits than float keeps (about 7)")]
        [InlineData("Int32", "double", null)]
        [InlineData("Decimal(16,2)", "double unsigned", "a number has more digits than double keeps (about 15), or if a number is negative")]
        // Days and times.
        [InlineData("Date", "date", null)]
        [InlineData("Date", "datetime", null, "Fact: The time of day is 00:00:00.")]
        [InlineData("Date", "timestamp", "!")]
        [InlineData("DateTime(6)", "timestamp(6)", "!")]
        [InlineData("DateTime(6)", "date", "!")]
        [InlineData("DateTime(6)", "datetime(3)", "a time has more than 3 digits of a second")]
        [InlineData("DateTime(7)", "datetime(3)", "a time has more than 3 digits of a second")]
        [InlineData("DateTime(7)", "datetime(6)", null, Seventh)]
        [InlineData("Instant(0)", "datetime", null, NoOffset)]
        [InlineData("Instant(6)", "timestamp(3)", "a time is before 1970-01-01 00:00:01 or after 2038-01-19 03:14:07 in UTC, or if a time has more than 3 digits of a second", Moment)]
        [InlineData("Time(3)", "time(6)", null)]
        [InlineData("Time(3)", "time", "a time has more than 0 digits of a second")]
        [InlineData("Time(3)", "datetime", "!")]
        // Texts.
        [InlineData("Text(5)", "varchar(5)", null)]
        [InlineData("Text(6)", "varchar(5)", "a text has more than 5 characters")]
        [InlineData("Text(5)", "char(5)", "a text ends with a blank, which the column cuts off")]
        [InlineData("Text(63)", "tinytext", null)]
        [InlineData("Text(64)", "tinytext", "a text takes more than 255 bytes")]
        [InlineData("Text", "text", "a text takes more than 65535 bytes")]
        [InlineData("Text", "longtext", null)]
        [InlineData("Json", "longtext", null)]
        [InlineData("Json", "json", DeepJson, Json)]
        [InlineData("Uuid", "varchar(36)", null, "Fact: The values are written as text.")]
        [InlineData("Uuid", "varchar(35)", "a value has more than 35 characters", "Fact: The values are written as text.")]
        [InlineData("Instant(6)", "varchar(32)", null, "Fact: The values are written as text.")]
        [InlineData("Decimal", "varchar(40)", "a value has more than 40 characters", "Fact: The values are written as text.")]
        [InlineData("Boolean", "varchar(4)", "a value has more than 4 characters", "Fact: The values are written as text.")]
        [InlineData("Text", "int", "a text isn't exactly how a value of int is written")]
        [InlineData("Text", "timestamp", "a text isn't exactly how a value of timestamp is written", Moment)]
        [InlineData("Text", "json", "a text isn't JSON, or if " + DeepJson, Json)]
        [InlineData("Text", "enum('a','b')", "a text isn't one of the column's values, exactly as they are defined")]
        [InlineData("Text", "set('a','b')", "a text isn't one or more of the column's values, in the order in which they are defined")]
        // Bytes.
        [InlineData("Binary", "longblob", null)]
        [InlineData("Binary", "blob", "a value has more than 65535 bytes")]
        [InlineData("Binary(5)", "varbinary(5)", null)]
        [InlineData("Binary(5)", "binary(5)", "a value doesn't have exactly 5 bytes")]
        [InlineData("Binary", "longtext", "!")]
        [InlineData("Text", "longblob", "!")]
        [InlineData("Uuid", "binary(16)", "!")]
        // Never.
        [InlineData("Text", "point", "!")]
        [InlineData("Text", "vector(3)", "!")]
        [InlineData("Json", "enum('a','b')", "!")]
        [InlineData("Int32", "json", "!")]
        public void Each_pair_of_types(string shared, string target, string? stopsIf, params string[] remarks)
        {
            var column = Append(Table(Column("c", Shared(shared))), Target(target)).Review.Columns[0];

            if (stopsIf == "!")
            {
                Assert.Equal([$"Blocks: Its values can't go into the target's column, which is {(target[0] == 'e' ? "enum" : target)}."], Texts(column.Remarks));
                return;
            }
            Assert.Equal(stopsIf, column.StopsIf);
            Assert.Equal(remarks, Texts(column.Remarks));
        }

        [Theory]
        [InlineData("Uuid", "uuid", OtherUuid)]
        [InlineData("Text", "uuid", "a text isn't exactly how a value of uuid is written, or if " + OtherUuid)]
        [InlineData("Text", "inet6", "MariaDB can't read a text as inet6", "Loss: MariaDB reads each text as inet6 by its own rules: it can round it, shorten it or write it in another way.")]
        [InlineData("Uuid", "inet6", "!")]
        [InlineData("Text", "float", "a text isn't exactly how a value of float is written", "Fact: A negative zero (-0) is stored as 0.")]
        [InlineData("Int32", "double", null)]
        [InlineData("Instant(0)", "timestamp", "a time is before 1970-01-01 00:00:01 or after 2106-02-07 06:28:15 in UTC", "Loss: MariaDB keeps the moment, not the offset it was written in.")]
        public void Pairs_that_only_MariaDb_has(string shared, string target, string? stopsIf, params string[] remarks)
        {
            var column = Append(Table(Column("c", Shared(shared))), MariaDb, Target(target, server: MariaDb)).Review.Columns[0];

            Assert.Equal(stopsIf == "!" ? null : stopsIf, column.StopsIf);
            Assert.Equal(stopsIf == "!" ? [$"Blocks: Its values can't go into the target's column, which is {target}."] : remarks, Texts(column.Remarks));
        }

        [Fact]
        public void A_column_that_lacks_characters()
        {
            string? StopsIf(string shared, string set) => Append(Table(Column("c", Shared(shared))), Target("varchar(50)", set: set)).Review.Columns[0].StopsIf;

            Assert.Equal("a text has a character that the column's character set lacks (latin1)", StopsIf("Text(50)", "latin1"));
            Assert.Equal("a text has a character that the column's character set lacks (utf8mb3)", StopsIf("Text(50)", "utf8mb3"));
            Assert.Null(StopsIf("Uuid", "latin1"));
        }

        [Fact]
        public void A_NULL_can_stop_the_copy_when_the_target_takes_none()
        {
            Assert.Equal("a value is NULL", Append(Table(Column("c", SharedType.Int32)), Target("int", nullable: false)).Review.Columns[0].StopsIf);
            Assert.Null(Append(Table(Column("c", SharedType.Int32, nullable: false)), Target("int", nullable: false)).Review.Columns[0].StopsIf);
        }

        [Fact]
        public void Columns_are_matched_by_name_and_else_by_the_only_one_that_differs_in_case()
        {
            var plan = Append(Table(Column("a", SharedType.Int32), Column("A", SharedType.Int32), Column("B", SharedType.Int32), Column("C", SharedType.Int32), Column("c", SharedType.Int32), Column("x", SharedType.Int32)),
                Target("int", name: "a"), Target("int", name: "b"), Target("int", name: "c"));

            Assert.Equal(["a", null, "b", null, "c", null], plan.Review.Columns.Select(column => column.TargetName));
            Assert.Equal(["A", "C", "x"], plan.Review.SkippedColumns);
            Assert.Equal(["a", "B", "c"], plan.Columns.Select(column => column.Source.Name));
            // Two that differ only in case, and none of the same name.
            Assert.Equal(["Id", "iD"], Append(Table(Column("Id", SharedType.Int32), Column("iD", SharedType.Int32), Column("x", SharedType.Int32)), Target("int", name: "id"), Target("int", name: "x")).Review.SkippedColumns);
        }

        [Fact]
        public void What_the_target_fills_and_what_it_needs()
        {
            var review = Append(Table(Column("id", SharedType.Int32), Column("g", SharedType.Int32)), Target("int", name: "id"), Target("int", name: "g", extra: "STORED GENERATED"),
                Target("int", nullable: false, name: "needed"), Target("int", nullable: false, name: "filled", hasDefault: true), Target("int", nullable: false, name: "numbered", extra: "auto_increment")).Review;

            Assert.Equal(["Loss: Not copied: MySQL fills the target's column itself."], Texts(review.Columns[1].Remarks));
            Assert.Empty(review.SkippedColumns);
            Assert.Equal(["Blocks: Column needed of the target takes no NULL and has no default, and no column of the source goes into it."], Texts(review.Remarks));
            Assert.Null(review.CreateTable);
        }

        [Fact]
        public void The_table_itself()
        {
            var source = Table(Column("c", SharedType.Int32));

            Assert.Equal(["Blocks: The table t uses the storage engine MyISAM, which can't undo a copy that fails half-way. Copy into a new table instead."],
                Texts(MySqlTransferSql.Append(source, Existing(MySql, [Target("int")], "MyISAM", "NO"), MaxPacket).Review.Remarks));
        }

        // A row travels in one statement.
        [Theory]
        [InlineData("Text", true)]
        [InlineData("Json", true)]
        [InlineData("Text(250)", false)]
        [InlineData("Text(251)", true)]
        [InlineData("Int64", false)]
        public void Rows_that_can_be_longer_than_a_statement(string shared, bool expected)
        {
            var review = Create(Table(Column("c", Shared(shared))), place: new MySqlTransferPlace("shop", true, null, 1000)).Review;

            Assert.Equal(expected ? ["Fact: The server takes at most 1,000 bytes in one statement (max_allowed_packet). A row that is longer stops the copy."] : [], Texts(review.Remarks));
        }
    }
}
