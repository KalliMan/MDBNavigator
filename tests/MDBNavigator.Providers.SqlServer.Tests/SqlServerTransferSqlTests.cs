using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // What a table of another database type becomes in SQL Server, and which of its columns go into which existing ones.
    public class SqlServerTransferSqlTests
    {
        private static readonly SqlServerNewTable Free = new(HasSchema: true, IsTaken: false, HasDatabaseTriggers: false);

        internal static SharedColumn Column(string name, SharedType type, int? key = null, bool nullable = true, bool numbered = false)
            => new() { Name = name, Type = type, SourceType = "its type", IsNullable = nullable && key is null, KeyPosition = key, IsNumbered = numbered };

        private static SharedTable Table(params SharedColumn[] columns) => new() { Schema = "public", Name = "source", Columns = columns };

        private static SqlServerTransferPlan Create(SharedTable source, SqlServerNewTable? place = null, string table = "t", (string, string)? sameNames = null)
            => SqlServerTransferSql.Create(source, "dbo", table, "shop", place ?? Free, sameNames);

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

        // "decimal(10,2)", "nvarchar(max)", "int", as the catalog has them.
        internal static SqlServerEditColumn Target(string type, bool nullable = true, bool padded = true, string collation = "Polish_CI_AS", bool encrypted = false, bool xmlSchema = false)
            => new(Row("c", type, nullable, padded, collation, encrypted: encrypted, xmlSchema: xmlSchema));

        private static SqlServerEditColumnRow Row(string name, string type, bool nullable = true, bool padded = true, string collation = "Polish_CI_AS", bool hasDefault = false,
            bool computed = false, bool identity = false, bool encrypted = false, bool xmlSchema = false, int triggers = 0, int insteadOf = 0)
        {
            var (typeName, numbers) = Parts(type);
            var first = numbers.Length > 0 ? numbers[0] : 0;
            var isText = typeName.EndsWith("char", StringComparison.Ordinal) || typeName is "text" or "ntext";
            return new SqlServerEditColumnRow
            {
                Name = name, TypeName = typeName, BaseTypeName = typeName,
                MaxLength = (short)(typeName switch
                {
                    "nchar" or "nvarchar" => first < 0 ? -1 : first * 2,
                    "char" or "varchar" or "binary" or "varbinary" => first,
                    _ => 16
                }),
                Precision = (byte)(typeName == "decimal" ? first : 0), Scale = (byte)(typeName == "decimal" ? numbers[1] : Math.Max(first, 0)),
                Collation = isText ? collation : null, IsAnsiPadded = padded, IsNullable = nullable, HasDefault = hasDefault, IsComputed = computed, IsIdentity = identity,
                IsEncrypted = encrypted, HasXmlSchema = xmlSchema, Triggers = triggers, InsteadOfTriggers = insteadOf
            };
        }

        private static (string Name, int[] Numbers) Parts(string text)
        {
            var parts = text.TrimEnd(')').Split('(');
            return (parts[0], parts.Length == 1 ? [] : [.. parts[1].Split(',').Select(part => part == "max" ? -1 : int.Parse(part, CultureInfo.InvariantCulture))]);
        }

        // ---- A new table ----

        [Theory]
        [InlineData("Boolean", "bit", null)]
        [InlineData("Int16", "smallint", null)]
        [InlineData("Int32", "int", null)]
        [InlineData("Int64", "bigint", null)]
        [InlineData("Decimal(5,2)", "decimal(5,2)", null)]
        [InlineData("Decimal(38,38)", "decimal(38,38)", null)]
        [InlineData("Decimal", "decimal(38,10)", "a number has more than 28 digits before the point or more than 10 after it",
            "Fact: The source sets no limit to the digits. SQL Server needs one: 28 before the point and 10 after it.")]
        [InlineData("Decimal(39,0)", "decimal(38,0)", "a number has more than 38 digits before the point", "Fact: A decimal has at most 38 digits in SQL Server.")]
        [InlineData("Decimal(60,20)", "decimal(38,20)", "a number has more than 18 digits before the point", "Fact: A decimal has at most 38 digits in SQL Server.")]
        [InlineData("Decimal(50,45)", "decimal(38,38)", "a number has more than 0 digits before the point or more than 38 after it", "Fact: A decimal has at most 38 digits in SQL Server.")]
        [InlineData("Float32", "real", "a number is NaN, infinite or closer to zero than 1.2E-38")]
        [InlineData("Float64", "float", "a number is NaN, infinite or closer to zero than 2.3E-308")]
        [InlineData("Text", "nvarchar(max)", null)]
        [InlineData("Text(0)", "nvarchar(1)", null)]
        [InlineData("Text(1)", "nvarchar(1)", "a text is longer than 1, where an emoji counts as two")]
        [InlineData("Text(4000)", "nvarchar(4000)", "a text is longer than 4000, where an emoji counts as two")]
        [InlineData("Text(4001)", "nvarchar(max)", null, "Loss: The limit of 4001 characters is not kept: nvarchar has none above 4000.")]
        [InlineData("Binary", "varbinary(max)", null)]
        [InlineData("Binary(0)", "varbinary(1)", null)]
        [InlineData("Binary(8000)", "varbinary(8000)", null)]
        [InlineData("Binary(8001)", "varbinary(max)", null, "Loss: The limit of 8001 bytes is not kept: varbinary has none above 8000.")]
        [InlineData("Date", "date", null)]
        [InlineData("Time(0)", "time(0)", null)]
        [InlineData("Time(7)", "time(7)", null)]
        [InlineData("DateTime(6)", "datetime2(6)", null)]
        [InlineData("Instant(6)", "datetimeoffset(6)", null)]
        [InlineData("Uuid", "uniqueidentifier", null)]
        [InlineData("Json", "nvarchar(max)", null, "Fact: JSON is stored as text, character by character. SQL Server doesn't check later values.")]
        public void Each_shared_type_has_a_type_in_a_new_table(string shared, string expected, string? stopsIf, params string[] remarks)
        {
            var review = Create(Table(Column("c", Shared(shared)))).Review;

            var column = Assert.Single(review.Columns);
            Assert.Equal("c", column.TargetName);
            Assert.Equal(expected, column.TargetType);
            Assert.Equal(stopsIf, column.StopsIf);
            Assert.Equal(remarks, column.Remarks.Select(remark => $"{remark.Weight}: {remark.Text}"));
            Assert.Equal($"CREATE TABLE [dbo].[t]\n(\n    [c] {expected} NULL\n);", review.CreateTable);
            Assert.Null(review.Blocker);
        }

        [Fact]
        public void The_statement_has_the_key_and_what_is_run_adds_it_after_the_rows()
        {
            var plan = Create(Table(Column("a]b", SharedType.Int32, key: 2), Column("Name", SharedType.Text(40), nullable: false), Column("k", SharedType.Int64, key: 1), Column("note", SharedType.Text())));

            Assert.Equal("CREATE TABLE [dbo].[t]\n(\n    [a]]b] int NOT NULL,\n    [Name] nvarchar(40) NOT NULL,\n    [k] bigint NOT NULL,\n    [note] nvarchar(max) NULL,\n    PRIMARY KEY CLUSTERED ([k], [a]]b])\n);", plan.Review.CreateTable);
            Assert.Equal("CREATE TABLE [dbo].[t]\n(\n    [a]]b] int NOT NULL,\n    [Name] nvarchar(40) NOT NULL,\n    [k] bigint NOT NULL,\n    [note] nvarchar(max) NULL\n);", plan.Target.CreateTable());
            Assert.Equal("ALTER TABLE [dbo].[t] ADD PRIMARY KEY CLUSTERED ([k], [a]]b]);", plan.Target.AddPrimaryKey);
            Assert.Equal("copy", plan.Target.Action);
            Assert.Empty(plan.Review.Notes());
        }

        private const string Numbers = "Fact: SQL Server numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands.";
        private const string PlainNumber = "Loss: The new column is a plain number, and SQL Server won't number new rows by itself: ";

        [Theory]
        [InlineData("Int16", "smallint")]
        [InlineData("Int32", "int")]
        [InlineData("Int64", "bigint")]
        [InlineData("Decimal(20,0)", "decimal(20,0)")]
        public void A_numbered_column_becomes_an_identity(string shared, string expected)
        {
            var plan = Create(Table(Column("id", Shared(shared), key: 1, numbered: true), Column("v", SharedType.Int32)));

            const string table = "CREATE TABLE [dbo].[t]\n(\n    [id] {0} IDENTITY(1,1) NOT NULL,\n    [v] int NULL";
            Assert.Equal(string.Format(CultureInfo.InvariantCulture, table, expected) + ",\n    PRIMARY KEY CLUSTERED ([id])\n);", plan.Review.CreateTable);
            Assert.Equal(string.Format(CultureInfo.InvariantCulture, table, expected) + "\n);", plan.Target.CreateTable());
            Assert.StartsWith("SET IDENTITY_INSERT [dbo].[t] ON;\nINSERT INTO [dbo].[t] WITH (TABLOCK) ([id], [v])", plan.Target.InsertStaged());
            Assert.Equal(expected, plan.Review.Columns[0].TargetType);
            Assert.Equal([Numbers], Texts(plan.Review.Columns[0]));
            Assert.Null(plan.Review.Columns[0].StopsIf);
        }

        [Theory]
        [InlineData("Int32", true, "it numbers only columns that take no NULL")]
        [InlineData("Decimal(5,2)", false, "it doesn't number columns of type decimal(5,2)")]
        [InlineData("Decimal", false, "it doesn't number columns of type decimal(38,10)")]
        public void A_column_that_cannot_be_an_identity_is_a_plain_number(string shared, bool nullable, string why)
        {
            var plan = Create(Table(Column("id", Shared(shared), nullable: nullable, numbered: true)));

            Assert.DoesNotContain("IDENTITY", plan.Review.CreateTable!, StringComparison.Ordinal);
            Assert.DoesNotContain("IDENTITY", plan.Target.InsertStaged(), StringComparison.Ordinal);
            Assert.Equal(PlainNumber + why + ".", Texts(plan.Review.Columns[0]).Last());
        }

        [Fact]
        public void Of_several_numbered_columns_the_keys_becomes_the_identity()
        {
            var first = Column("a", SharedType.Int32, nullable: false, numbered: true);
            var second = Column("b", SharedType.Int32, nullable: false, numbered: true);

            var keyed = Create(Table(Column("n", SharedType.Int32, numbered: true), first, Column("id", SharedType.Int64, key: 1, numbered: true))).Review.Columns;
            Assert.Equal([PlainNumber + "it numbers only columns that take no NULL."], Texts(keyed[0]));
            Assert.Equal([PlainNumber + "it numbers only one column of a table, and that is id."], Texts(keyed[1]));
            Assert.Equal([Numbers], Texts(keyed[2]));

            var without = Create(Table(first, second));
            Assert.Contains("[a] int IDENTITY(1,1) NOT NULL,\n    [b] int NOT NULL", without.Review.CreateTable!, StringComparison.Ordinal);
            Assert.Equal([PlainNumber + "it numbers only one column of a table, and that is a."], Texts(without.Review.Columns[1]));
        }

        private static IEnumerable<string> Texts(TransferColumnReview column) => column.Remarks.Select(remark => $"{remark.Weight}: {remark.Text}");

        private const string TextKey = "Fact: In a key SQL Server compares texts by the database's collation and without the blanks at the end. When two keys of the source are the same there, as \"a\" and \"A\" often are, the copy fails.";
        private const string BytesKey = "Fact: In a key SQL Server compares bytes without the zero bytes at the end. When two keys of the source are the same there, the copy fails.";

        [Theory]
        [InlineData("Int32", "Uuid", "CLUSTERED")]
        [InlineData("Int32", "Text(448)", "CLUSTERED", TextKey)]
        [InlineData("Int32", "Text(449)", "NONCLUSTERED", "Fact: The primary key is nonclustered: its values can take 902 bytes, and a clustered key ends at 900.", TextKey)]
        [InlineData("Int32", "Binary(1696)", "NONCLUSTERED", "Fact: The primary key is nonclustered: its values can take 1,700 bytes, and a clustered key ends at 900.", BytesKey)]
        [InlineData("Int32", "Binary(1697)", null, "Loss: The new table gets no primary key: its values can take 1,701 bytes, and SQL Server's keys end at 1,700.")]
        [InlineData("Int32", "Text", null, "Loss: The new table gets no primary key: column b of the key is nvarchar(max), which SQL Server doesn't take in a key.")]
        [InlineData("Json", "Int32", null, "Loss: The new table gets no primary key: column a of the key is nvarchar(max), which SQL Server doesn't take in a key.")]
        public void The_key_is_as_wide_as_SQL_Server_takes_it(string a, string b, string? expected, params string[] remarks)
        {
            var plan = Create(Table(Column("a", Shared(a), key: 1), Column("b", Shared(b), key: 2)));

            Assert.Equal(expected is null ? null : $"ALTER TABLE [dbo].[t] ADD PRIMARY KEY {expected} ([a], [b]);", plan.Target.AddPrimaryKey);
            Assert.Equal(expected is not null, plan.Review.CreateTable!.Contains($"PRIMARY KEY {expected} ([a], [b])", StringComparison.Ordinal));
            Assert.Equal(remarks, plan.Review.Remarks.Select(remark => $"{remark.Weight}: {remark.Text}"));
            // Without the key, too: they had no NULL where they come from.
            Assert.Contains("[a] " + plan.Review.Columns[0].TargetType + " NOT NULL", plan.Review.CreateTable!, StringComparison.Ordinal);
            Assert.Null(plan.Review.Blocker);
        }

        [Fact]
        public void A_key_with_a_column_that_is_left_out_is_none()
        {
            // The rest of a key says nothing about the rows. SharedTable gives no key then, and TransferReview.Of says so.
            var source = new SharedTable { Schema = "s", Name = "t", Columns = [Column("a", SharedType.Int32, key: 1)], LeftOut = [new LeftOutColumn("b", "point", "it has no text form", true)] };

            var plan = Create(source);

            Assert.Null(plan.Target.AddPrimaryKey);
            Assert.Equal(["The new table gets no primary key: column b of the key isn't copied.", "Column b: Not copied: it has no text form."], plan.Review.Notes());
        }

        [Fact]
        public void What_speaks_against_the_new_table()
        {
            var one = Table(Column("id", SharedType.Int32));
            var name129 = new string('n', 129);

            Assert.Equal("Schema dbo does not exist in shop.", Create(one, new SqlServerNewTable(false, false, false)).Review.Blocker);
            Assert.Equal("Something named dbo.t already exists in shop. Choose another name, or add the rows to it if it is a table.", Create(one, new SqlServerNewTable(true, true, false)).Review.Blocker);
            Assert.Equal("A name that begins with # makes a temporary table, which would be gone right after the copy.", Create(one, table: "#t").Review.Blocker);
            Assert.NotNull(Create(one, table: name129).Review.Blocker);
            Assert.Equal("The table name has a character that SQL Server doesn't take in a name.", Create(one, table: "a" + (char)0).Review.Blocker);
            Assert.Equal("The column names ID and id are the same name in shop.", Create(one, sameNames: ("ID", "id")).Review.Blocker);
            Assert.Equal($"Column {name129}: The name is longer than SQL Server's limit of 128 characters.", Create(Table(Column(name129, SharedType.Int32))).Review.Blocker);
            Assert.Equal($"Column {(char)0xFFFF}: The column name has a character that SQL Server doesn't take in a name.", Create(Table(Column($"{(char)0xFFFF}", SharedType.Int32))).Review.Blocker);
            Assert.Null(Create(Table([.. Enumerable.Range(0, 1024).Select(i => Column($"c{i}", SharedType.Int32))])).Review.Blocker);
            Assert.Equal("A table can have at most 1,024 columns in SQL Server, and this one has 1,025.",
                Create(Table([.. Enumerable.Range(0, 1025).Select(i => Column($"c{i}", SharedType.Int32))])).Review.Blocker);
            // The statement is there all the same: the user can change it and run it.
            Assert.Equal("CREATE TABLE [dbo].[#t]\n(\n    [id] int NULL\n);", Create(one, table: "#t").Review.CreateTable);
        }

        [Fact]
        public void A_table_without_a_column_that_can_be_copied_is_reviewed()
        {
            var review = Create(new SharedTable { Schema = "s", Name = "t", Columns = [], LeftOut = [new LeftOutColumn("b", "point", "it has no text form", false)] }).Review;

            Assert.Equal("No column of the table can be copied.", review.Blocker);
            Assert.NotNull(review.CreateTable);
        }

        // ---- An existing table ----

        private const string AsText = "Fact: The values are written as text.";
        private const string InUtc = "Loss: The target's column keeps no offset: the times are stored in UTC.";
        private const string Midnight = "Fact: The time of day is 00:00:00.";
        private const string NoSign = "Fact: A negative zero (-0) is stored as 0.";

        // stopsIf: "never" for a pair that no value can take.
        [Theory]
        [InlineData("Int16", "tinyint", "a number is beyond tinyint")]
        [InlineData("Int16", "smallint", null)]
        [InlineData("Int64", "int", "a number is beyond int")]
        [InlineData("Boolean", "int", null)]
        [InlineData("Decimal(9,0)", "int", null)]
        [InlineData("Decimal(10,0)", "int", "a number is beyond int")]
        [InlineData("Decimal(5,2)", "int", "a number isn't whole or is beyond int")]
        [InlineData("Decimal", "bigint", "a number isn't whole or is beyond bigint")]
        [InlineData("Float64", "bigint", "a number isn't whole or is beyond bigint", NoSign)]
        [InlineData("Text", "int", "a text isn't exactly how a value of int is written")]
        [InlineData("Date", "int", "never")]
        [InlineData("Int32", "bit", "a number isn't 0 or 1")]
        [InlineData("Boolean", "bit", null)]
        [InlineData("Int32", "decimal(10,0)", null)]
        [InlineData("Int32", "decimal(10,1)", "a number has more than 9 digits before the point")]
        [InlineData("Decimal(12,3)", "decimal(12,2)", "a number has more than 2 digits after the point")]
        [InlineData("Decimal(12,2)", "decimal(12,3)", "a number has more than 9 digits before the point")]
        [InlineData("Float32", "decimal(10,2)", "a number is NaN or infinite, or has more than 8 digits before the point or more than 2 after it", NoSign)]
        [InlineData("Boolean", "decimal(10,0)", "never")]
        [InlineData("Decimal(18,4)", "money", null)]
        [InlineData("Decimal(19,4)", "money", "a number is beyond money")]
        [InlineData("Decimal(10,5)", "smallmoney", "a number is beyond smallmoney or has more than 4 digits after the point")]
        [InlineData("Int64", "money", "a number is beyond money")]
        [InlineData("Int32", "money", null)]
        [InlineData("Int32", "float", null)]
        [InlineData("Int64", "float", "a number has more digits than float keeps (about 15)")]
        [InlineData("Decimal(6,2)", "real", null)]
        [InlineData("Decimal(7,2)", "real", "a number has more digits than real keeps (about 7)")]
        [InlineData("Float32", "float", "a number is NaN or infinite")]
        [InlineData("Float64", "real", "a number is NaN, infinite or beyond real, or has more digits than real keeps (about 7)")]
        [InlineData("Date", "date", null)]
        [InlineData("DateTime(0)", "date", "never")]
        [InlineData("Time(6)", "time(3)", "a time has more than 3 digits of a second")]
        [InlineData("Date", "datetime2(0)", null, Midnight)]
        [InlineData("DateTime(6)", "datetime2(7)", null)]
        [InlineData("DateTime(0)", "datetime", "a date is before 1753")]
        [InlineData("DateTime(3)", "datetime", "a date is before 1753, or if a time isn't one of datetime's steps, which end in .000, .003 or .007 seconds")]
        [InlineData("Date", "smalldatetime", "a date isn't from 1900-01-01 to 2079-06-06", Midnight)]
        [InlineData("DateTime(0)", "smalldatetime", "a date isn't from 1900-01-01 to 2079-06-06, or if a time has seconds")]
        [InlineData("Instant(6)", "datetime2(6)", null, InUtc)]
        [InlineData("Instant(7)", "datetime2(3)", "a time has more than 3 digits of a second", InUtc)]
        [InlineData("Instant(0)", "datetime", "a date is before 1753", InUtc)]
        [InlineData("Instant(6)", "datetime", "a date is before 1753, or if a time isn't one of datetime's steps, which end in .000, .003 or .007 seconds", InUtc)]
        [InlineData("Instant(6)", "smalldatetime", "a date isn't from 1900-01-01 to 2079-06-06, or if a time has seconds", InUtc)]
        [InlineData("Instant(6)", "date", "never")]
        [InlineData("Instant(6)", "time(7)", "never")]
        [InlineData("DateTime(0)", "datetimeoffset(7)", "never")]
        [InlineData("Instant(6)", "datetimeoffset(6)", null)]
        [InlineData("Instant(6)", "datetimeoffset(0)", "a time has more than 0 digits of a second")]
        [InlineData("Uuid", "uniqueidentifier", null)]
        [InlineData("Text(36)", "uniqueidentifier", "a text isn't exactly how a value of uniqueidentifier is written")]
        [InlineData("Text(20)", "nvarchar(40)", null)]
        [InlineData("Text(20)", "nvarchar(39)", "a text is longer than 39, where an emoji counts as two")]
        [InlineData("Text", "ntext", null)]
        [InlineData("Json", "nvarchar(max)", null)]
        [InlineData("Text(10)", "varchar(40)", "a text has a character that the column's character set lacks (collation Polish_CI_AS)")]
        [InlineData("Text(10)", "varchar(39)", "a text has a character that the column's character set lacks (collation Polish_CI_AS), or if a text takes more than 39 bytes")]
        [InlineData("Text(5)", "nchar(10)", null, "Fact: SQL Server fills shorter texts up with blanks, because the target's column is nchar(10).")]
        [InlineData("Int32", "varchar(11)", null, AsText)]
        [InlineData("Int32", "varchar(10)", "a value has more than 10 characters", AsText)]
        [InlineData("Float32", "varchar(15)", null, AsText)]
        [InlineData("Float32", "varchar(14)", "a value has more than 14 characters", AsText)]
        [InlineData("Uuid", "nvarchar(36)", null, AsText)]
        [InlineData("Instant(6)", "varchar(32)", null, AsText)]
        [InlineData("Decimal(5,2)", "varchar(8)", null, AsText)]
        [InlineData("Decimal", "varchar(100)", "a value has more than 100 characters", AsText)]
        [InlineData("Binary", "nvarchar(max)", "never")]
        [InlineData("Text", "varbinary(max)", "never")]
        [InlineData("Binary(8)", "varbinary(8)", null)]
        [InlineData("Binary", "varbinary(8)", "a value has more than 8 bytes")]
        [InlineData("Binary(8)", "binary(8)", "a value doesn't have exactly 8 bytes")]
        [InlineData("Binary", "image", null)]
        [InlineData("Text", "xml", "a text isn't well-formed XML", "Loss: SQL Server keeps what the XML says, not its exact characters: an XML declaration, for example, is dropped.")]
        [InlineData("Json", "xml", "never")]
        [InlineData("Text", "sql_variant", "never")]
        [InlineData("Text", "json", "never")]
        [InlineData("Json", "json", "never")]
        public void Each_pair_says_what_can_go_wrong(string shared, string target, string? stopsIf, params string[] remarks)
        {
            var (never, stops, says) = SqlServerTransferSql.Pair(Column("c", Shared(shared)), Target(target));

            if (stopsIf == "never")
            {
                Assert.Equal($"Its values can't go into the target's column, which is {Target(target).Column.DataTypeName}.", never);
                return;
            }
            Assert.Null(never);
            Assert.Equal(stopsIf, stops);
            Assert.Equal(remarks, says.Select(remark => $"{remark.Weight}: {remark.Text}"));
        }

        [Fact]
        public void Pairs_that_the_column_itself_decides()
        {
            string? Never(SharedType type, SqlServerEditColumn target) => SqlServerTransferSql.Pair(Column("c", type), target).Never;
            string? StopsIf(SharedColumn source, SqlServerEditColumn target) => SqlServerTransferSql.Pair(source, target).StopsIf;

            Assert.Equal("The target's column is encrypted (Always Encrypted), and the app doesn't have its key.", Never(SharedType.Int32, Target("int", encrypted: true)));
            Assert.Equal("The target's column has an XML schema, and SQL Server rewrites values by it.", Never(SharedType.Text(), Target("xml", xmlSchema: true)));
            Assert.Equal("a value is NULL", StopsIf(Column("c", SharedType.Int32), Target("int", nullable: false)));
            Assert.Null(StopsIf(Column("c", SharedType.Int32, nullable: false), Target("int", nullable: false)));
            Assert.Equal("a number is beyond smallint, or if a value is NULL", StopsIf(Column("c", SharedType.Int32), Target("smallint", nullable: false)));
            Assert.Equal("a text ends with a blank, which the column cuts off",
                StopsIf(Column("c", SharedType.Text(2)), Target("varchar(8)", padded: false, collation: "Latin1_General_100_CI_AS_SC_UTF8")));
            Assert.Equal("a value ends with a zero byte, which the column cuts off", StopsIf(Column("c", SharedType.Binary(2)), Target("varbinary(8)", padded: false)));
        }

        // Values that a column may refuse, for each shared type.
        private static readonly Dictionary<string, string[]> Values = new()
        {
            ["Boolean"] = ["true", "false"],
            ["Int16"] = ["0", "1", "-1", "255", "32767", "-32768"],
            ["Int32"] = ["0", "1", "2147483647", "-2147483648"],
            ["Int64"] = ["0", "1", "9223372036854775807", "-9223372036854775808"],
            ["Decimal"] = ["0", "1", "0.5", "-0.00000000001", "123456789012345678901234567890", "9999999999999999999999999999999999999999"],
            ["Decimal(6,2)"] = ["0", "1", "0.5", "-9999.99"],
            ["Decimal(9,0)"] = ["0", "-999999999"],
            ["Decimal(38,38)"] = ["0", "-0.00000000000000000000000000000000000001"],
            ["Float32"] = ["0", "-0", "1", "0.1", "1E+17", "3.4028235E+38", "-1.1754944E-38", "1E-45", "NaN", "-Infinity"],
            ["Float64"] = ["0", "-0", "1", "0.1", "1E+17", "1.7976931348623157E+308", "-2.2250738585072014E-308", "5E-324", "NaN", "-Infinity", "0.1234567890123"],
            ["Text"] = ["", " ", "a", "1", "007", "true", "2026-12-23", new string('x', 9000), "\U0001F600\U0001F600\U0001F600", "ж", "<a/>"],
            ["Text(4)"] = ["", "abc ", "\U0001F600\U0001F600\U0001F600\U0001F600", "漢字漢字"],
            ["Binary"] = ["", "00", "0A0B0C", new string('A', 18000)],
            ["Binary(2)"] = ["", "00", "0A0B"],
            ["Date"] = ["0001-01-01", "1899-12-31", "2026-12-23", "9999-12-31"],
            ["Time(0)"] = ["00:00:00", "23:59:59"],
            ["Time(7)"] = ["00:00:00.0000001", "23:59:59.9999999"],
            ["DateTime(0)"] = ["0001-01-01 00:00:00", "2026-12-23 13:45:07", "9999-12-31 23:59:59"],
            ["DateTime(7)"] = ["2026-12-23 13:45:07.1234567", "9999-12-31 23:59:59.9999999"],
            ["Instant(0)"] = ["2026-12-23 13:45:07-14:00", "1753-01-01 01:59:59+02:00", "2079-06-06 10:00:00-14:00"],
            ["Instant(7)"] = ["2026-12-23 13:45:07.1234567+05:30", "0001-01-01 14:00:00+14:00", "9999-12-31 09:59:59.9999999-14:00"],
            ["Uuid"] = ["6f9619ff-8b86-d011-b42d-00c04fc964ff"],
            ["Json"] = ["{\"a\":\"\U0001F600\"}", "1", "null", new string('1', 9000)]
        };

        private static readonly string[] Targets =
        [
            "bit", "tinyint", "smallint", "int", "bigint", "decimal(5,2)", "decimal(38,0)", "decimal(38,10)", "decimal(38,38)", "money", "smallmoney", "real", "float", "date", "time(0)", "time(3)", "time(7)",
            "datetime2(0)", "datetime2(7)", "datetime", "smalldatetime", "datetimeoffset(0)", "datetimeoffset(7)", "uniqueidentifier", "char(3)", "varchar(5)", "varchar(16)", "varchar(max)", "text", "nchar(3)", "nvarchar(5)", "nvarchar(8)",
            "nvarchar(4000)", "nvarchar(max)", "ntext", "xml", "binary(2)", "varbinary(1)", "varbinary(2)", "varbinary(max)", "image"
        ];

        // A value that is refused although the review said nothing would be a surprise after an hour of copying. And a type that the
        // review refuses must not be one whose values all go in.
        [Fact]
        public void The_review_speaks_of_every_refusal()
        {
            foreach (var (shared, values) in Values)
            {
                foreach (var target in Targets.SelectMany(type => new[] { Target(type), Target(type, padded: false) }))
                {
                    var type = Shared(shared);
                    var pair = $"{shared} into {target.Type}{(target.KeepsTrailingBlanks ? "" : ", not padded")}";
                    var (never, stopsIf, _) = SqlServerTransferSql.Pair(Column("c", type, nullable: false), target);
                    var column = new SqlServerTransferColumn(Column("c", type), target);
                    foreach (var value in values)
                    {
                        Assert.True(SharedValue.Read(type, value).Text == value, $"{shared}: {value} isn't a shared text.");
                        var (text, problem) = column.ToImport(value);
                        problem ??= column.Import.Read(text).Problem;
                        // Only the server can say which characters a character set has.
                        problem ??= SqlServerEditValue.NeedsCodePageCheck(target, text!) ? "asked" : null;
                        Assert.False(problem is not null && never is null && stopsIf is null, $"{pair}: {value[..Math.Min(value.Length, 40)]} is refused ({problem}), and the review doesn't say so.");
                    }
                }
            }
        }

        [Fact]
        public void The_columns_of_an_existing_table_are_found_by_name()
        {
            var source = Table(Column("ID", SharedType.Int32, key: 1), Column("Name", SharedType.Text(5)), Column("name", SharedType.Text(5)), Column("total", SharedType.Int32), Column("rv", SharedType.Binary(8)), Column("other", SharedType.Int32),
                Column("bad", SharedType.Uuid));
            var target = new SqlServerEditTable("dbo", "t",
                [Row("id", "int", nullable: false, identity: true), Row("NAME", "nvarchar(10)"), Row("total", "int", computed: true), Row("rv", "timestamp", nullable: false), Row("bad", "int"),
                    Row("needed", "int", nullable: false), Row("filled", "int", nullable: false, hasDefault: true)]);

            var plan = SqlServerTransferSql.Append(source, target, NoDefaults);

            Assert.Null(plan.Review.CreateTable);
            Assert.Equal([("ID", "id"), ("Name", null), ("name", null), ("total", null), ("rv", null), ("other", null), ("bad", "bad")], plan.Review.Columns.Select(column => (column.Name, column.TargetName)));
            Assert.Equal(["Name", "name", "other"], plan.Review.SkippedColumns);
            Assert.Equal(["Column needed of the target takes no NULL and has no default, and no column of the source goes into it.",
                "Column total: Not copied: SQL Server fills the target's column itself.", "Column rv: Not copied: SQL Server fills the target's column itself.", "Column bad: Its values can't go into the target's column, which is int."], plan.Review.Notes());
            Assert.Equal("Column needed of the target takes no NULL and has no default, and no column of the source goes into it.", plan.Review.Blocker);
            Assert.Equal(["ID", "bad"], plan.Columns.Select(column => column.Source.Name));
        }

        private static readonly Dictionary<string, string> NoDefaults = [];
        private const string SequenceStays = "Loss: The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken.";

        // The defaults are as SQL Server 2022 writes them. An identity moves by itself.
        [Theory]
        [InlineData("int", "(NEXT VALUE FOR [dbo].[sq])", SequenceStays)]
        [InlineData("int", "(NEXT VALUE FOR [sq])", SequenceStays)]
        [InlineData("int", "(NEXT VALUE FOR [dbo].[we]]ird.na'me])", SequenceStays)]
        [InlineData("int", "(NEXT VALUE FOR [dbo].[sq]*(2))")]
        [InlineData("int", "((1)+NEXT VALUE FOR [dbo].[sq])")]
        [InlineData("int", "((5))")]
        [InlineData("int", null)]
        [InlineData("uniqueidentifier", "(NEXT VALUE FOR [sq])", "Blocks: Its values can't go into the target's column, which is uniqueidentifier.")]
        public void A_sequence_that_numbers_the_target_is_said(string type, string? value, params string[] expected)
        {
            var target = new SqlServerEditTable("dbo", "t", [Row("Id", type, nullable: false, hasDefault: value is not null, identity: value is null)]);
            var review = SqlServerTransferSql.Append(Table(Column("id", SharedType.Int32, nullable: false)), target, value is null ? NoDefaults : new() { ["Id"] = value }).Review;

            Assert.Equal(expected, Texts(review.Columns[0]));
        }

        [Fact]
        public void Triggers_of_an_existing_table_are_told()
        {
            TransferRemark Said(int triggers, int insteadOf) => Assert.Single(SqlServerTransferSql.Append(Table(Column("id", SharedType.Int32)),
                new SqlServerEditTable("dbo", "t", [Row("id", "int", triggers: triggers, insteadOf: insteadOf)]), NoDefaults).Review.Remarks);

            Assert.Equal(new TransferRemark(TransferRemarkWeight.Fact, "The target has triggers. Those for new rows run, and may change or remove the copied rows or add others."), Said(1, 0));
            Assert.Equal(new TransferRemark(TransferRemarkWeight.Blocks, "The target has a trigger that runs instead of an INSERT and decides what is stored, so a copy couldn't say which rows are there."), Said(1, 1));
        }
    }
}
