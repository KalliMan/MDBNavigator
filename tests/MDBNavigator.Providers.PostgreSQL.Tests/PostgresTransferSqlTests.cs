using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    // What a table of another database type becomes in PostgreSQL, and which of its columns go into which existing ones.
    public class PostgresTransferSqlTests
    {
        private static readonly PostgresNewTable Free = new(HasSchema: true, IsTaken: false);

        internal static SharedColumn Column(string name, SharedType type, int? key = null, bool nullable = true, bool numbered = false)
            => new() { Name = name, Type = type, SourceType = "its type", IsNullable = nullable && key is null, KeyPosition = key, IsNumbered = numbered };

        private static SharedTable Table(params SharedColumn[] columns) => new() { Schema = "dbo", Name = "source", Columns = columns };

        private static PostgresTransferPlan Create(SharedTable source, PostgresNewTable? place = null, string table = "t", string encoding = "UTF8", params string[] unwritable)
            => PostgresTransferSql.Create(source, "public", table, "shop", place ?? Free, new PostgresEncoding(encoding), unwritable.ToHashSet());

        private static PostgresTransferPlan Append(SharedTable source, params PostgresTransferTargetColumn[] columns)
            => PostgresTransferSql.Append(source, new PostgresTransferTarget("public", "t", false, false, false, true, columns), PostgresEncoding.Utf8);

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

        // "numeric(10,2)", "varchar(5)", "integer", as the catalog has them: the oid and the modifier.
        internal static PostgresTransferTargetColumn Target(string type, bool nullable = true, string name = "c")
        {
            var (typeName, numbers) = Parts(type);
            var first = numbers.Length > 0 ? numbers[0] : -1;
            var (id, modifier, kind, isReadAsText) = typeName switch
            {
                "boolean" => (16, -1, "b", false),
                "bytea" => (17, -1, "b", false),
                "char" => (18, -1, "b", false),
                "name" => (19, -1, "b", false),
                "bigint" => (20, -1, "b", false),
                "smallint" => (21, -1, "b", false),
                "integer" => (23, -1, "b", false),
                "text" => (25, -1, "b", true),
                "json" => (114, -1, "b", false),
                "xml" => (142, -1, "b", false),
                "real" => (700, -1, "b", false),
                "double precision" => (701, -1, "b", false),
                "money" => (790, -1, "b", false),
                "character" => (1042, first + 4, "b", false),
                "varchar" => (1043, first < 0 ? -1 : first + 4, "b", false),
                "date" => (1082, -1, "b", false),
                "time" => (1083, first, "b", false),
                "timestamp" => (1114, first, "b", false),
                "timestamptz" => (1184, first, "b", false),
                "numeric" => (1700, first < 0 ? -1 : ((first << 16) | (numbers[1] & 0x7FF)) + 4, "b", false),
                "uuid" => (2950, -1, "b", false),
                "jsonb" => (3802, -1, "b", false),
                "mood" => (90001, -1, "e", false),
                "citext" => (90002, -1, "b", true),
                "interval" => (1186, -1, "b", false),
                _ => throw new ArgumentException(type)
            };
            return new PostgresTransferTargetColumn { Name = name, DataType = type, TypeId = id, TypeModifier = modifier, TypeKind = kind, IsReadAsText = isReadAsText, IsNotNull = !nullable };
        }

        private static (string Name, int[] Numbers) Parts(string text)
        {
            var parts = text.TrimEnd(')').Split('(');
            return (parts[0], parts.Length == 1 ? [] : [.. parts[1].Split(',').Select(part => int.Parse(part, CultureInfo.InvariantCulture))]);
        }

        // ---- A new table ----

        private const string Nul = "a text has the character U+0000, which PostgreSQL can't store";
        private const string Jsonb = "Loss: JSON is kept by its value, not character by character: jsonb drops blanks and the order of the names, and when a name comes twice it keeps the last one.";
        private const string Seventh = "Loss: PostgreSQL keeps 6 digits of a second; a seventh is cut.";
        private const string Moment = "Loss: PostgreSQL keeps the moment, not the offset it was written in.";

        [Theory]
        [InlineData("Boolean", "boolean", null)]
        [InlineData("Int16", "smallint", null)]
        [InlineData("Int32", "integer", null)]
        [InlineData("Int64", "bigint", null)]
        [InlineData("Decimal(5,2)", "numeric(5,2)", null)]
        [InlineData("Decimal(1000,1000)", "numeric(1000,1000)", null)]
        [InlineData("Decimal(1001,2)", "numeric", null, "Loss: The limit of 1001 digits is not kept: numeric has none above 1000.")]
        [InlineData("Decimal", "numeric", "a number has more than 131072 digits before the point or more than 16383 after it")]
        [InlineData("Float32", "real", null)]
        [InlineData("Float64", "double precision", null)]
        [InlineData("Text", "text", Nul)]
        [InlineData("Text(0)", "character varying(1)", Nul)]
        [InlineData("Text(10485760)", "character varying(10485760)", Nul)]
        [InlineData("Text(10485761)", "text", Nul, "Loss: The limit of 10485761 characters is not kept: varchar has none above 10485760.")]
        [InlineData("Binary", "bytea", null)]
        [InlineData("Binary(8000)", "bytea", null, "Loss: The limit of 8000 bytes is not kept: bytea has none.")]
        [InlineData("Date", "date", null)]
        [InlineData("Time(0)", "time(0) without time zone", null)]
        [InlineData("Time(7)", "time(6) without time zone", null, Seventh)]
        [InlineData("DateTime(6)", "timestamp(6) without time zone", null)]
        [InlineData("DateTime(7)", "timestamp(6) without time zone", null, Seventh)]
        [InlineData("Instant(3)", "timestamp(3) with time zone", null, Moment)]
        [InlineData("Instant(7)", "timestamp(6) with time zone", null, Seventh, Moment)]
        [InlineData("Uuid", "uuid", null)]
        [InlineData("Json", "jsonb", "JSON has the character \\u0000 or half of a surrogate pair in a text, or a number beyond numeric", Jsonb)]
        public void Each_shared_type_has_a_type_in_a_new_table(string shared, string expected, string? stopsIf, params string[] remarks)
        {
            var review = Create(Table(Column("c", Shared(shared)))).Review;

            var column = Assert.Single(review.Columns);
            Assert.Equal("c", column.TargetName);
            Assert.Equal(expected, column.TargetType);
            Assert.Equal(stopsIf, column.StopsIf);
            Assert.Equal(remarks, Texts(column.Remarks));
            Assert.Equal($"CREATE TABLE \"public\".\"t\" (\n    \"c\" {expected}\n);", review.CreateTable);
            Assert.Null(review.Blocker);
        }

        [Fact]
        public void The_statement_has_the_key_and_what_is_run_adds_it_after_the_rows()
        {
            var plan = Create(Table(Column("a\"b", SharedType.Int32, key: 2), Column("Name", SharedType.Text(40), nullable: false), Column("k", SharedType.Int64, key: 1), Column("note", SharedType.Text())));

            const string columns = "CREATE TABLE \"public\".\"t\" (\n    \"a\"\"b\" integer NOT NULL,\n    \"Name\" character varying(40) NOT NULL,\n    \"k\" bigint NOT NULL,\n    \"note\" text";
            Assert.Equal(columns + ",\n    PRIMARY KEY (\"k\", \"a\"\"b\")\n);", plan.Review.CreateTable);
            Assert.Equal(columns + "\n);", plan.NewTable);
            Assert.Equal("ALTER TABLE \"public\".\"t\" ADD PRIMARY KEY (\"k\", \"a\"\"b\");", plan.AddPrimaryKey);
            Assert.Empty(plan.Review.Notes());
        }

        private const string Numbers = "Fact: PostgreSQL numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands.";

        [Theory]
        [InlineData("Int16", "smallint")]
        [InlineData("Int32", "integer")]
        [InlineData("Int64", "bigint")]
        public void A_numbered_column_becomes_an_identity(string shared, string expected)
        {
            var plan = Create(Table(Column("id", Shared(shared), key: 1, numbered: true), Column("n", Shared(shared), nullable: false, numbered: true)));

            // PostgreSQL numbers as many columns as there are.
            var table = $"CREATE TABLE \"public\".\"t\" (\n    \"id\" {expected} GENERATED BY DEFAULT AS IDENTITY NOT NULL,\n    \"n\" {expected} GENERATED BY DEFAULT AS IDENTITY NOT NULL";
            Assert.Equal(table + ",\n    PRIMARY KEY (\"id\")\n);", plan.Review.CreateTable);
            Assert.Equal(table + "\n);", plan.NewTable);
            Assert.All(plan.Review.Columns, column => Assert.Equal((expected, Numbers), (column.TargetType, Assert.Single(Texts(column.Remarks)))));
        }

        [Theory]
        [InlineData("Int32", true, "it numbers only columns that take no NULL")]
        [InlineData("Decimal(20,0)", false, "it doesn't number columns of type numeric(20,0)")]
        public void A_column_that_cannot_be_an_identity_is_a_plain_number(string shared, bool nullable, string why)
        {
            var plan = Create(Table(Column("id", Shared(shared), nullable: nullable, numbered: true)));

            Assert.DoesNotContain("IDENTITY", plan.NewTable!, StringComparison.Ordinal);
            Assert.Equal([$"Loss: The new column is a plain number, and PostgreSQL won't number new rows by itself: {why}."], Texts(plan.Review.Columns[0].Remarks));
        }

        // Together the longest values of the key's columns count, at four bytes for a character.
        [Theory]
        [InlineData("Text(650)", null, false)]
        [InlineData("Text(651)", null, true)]
        [InlineData("Text", null, true)]
        [InlineData("Binary(2600)", null, false)]
        [InlineData("Binary(2601)", null, true)]
        [InlineData("Text(400)", "Text(400)", true)]
        [InlineData("Int64", "Uuid", false)]
        public void A_key_that_can_be_too_long_for_an_index_is_said(string first, string? second, bool expected)
        {
            SharedColumn[] columns = [Column("a", Shared(first), key: 1), .. second is null ? Array.Empty<SharedColumn>() : [Column("b", Shared(second), key: 2)], Column("free", SharedType.Text())];
            var review = Create(Table(columns)).Review;

            Assert.All(review.Columns.SkipLast(1), column => Assert.Equal(expected, column.StopsIf?.EndsWith("the values of a key take more than about 2,700 bytes", StringComparison.Ordinal) ?? false));
            Assert.DoesNotContain("key", review.Columns[^1].StopsIf);
        }

        [Fact]
        public void A_key_whose_seventh_digit_is_cut_can_be_there_twice()
        {
            const string twice = "When two keys of the source differ only in the seventh digit of a second, the copy fails.";
            Assert.Contains(twice, Create(Table(Column("k", SharedType.DateTime(7), key: 1))).Review.Notes());
            Assert.DoesNotContain(twice, Create(Table(Column("k", SharedType.Int32, key: 1), Column("t", SharedType.DateTime(7)))).Review.Notes());
        }

        [Fact]
        public void What_speaks_against_a_new_table()
        {
            var source = Table(Column("id", SharedType.Int32));
            Assert.Equal("Something named public.t already exists in shop. Choose another name, or add the rows to it if it is a table.", Create(source, new PostgresNewTable(true, true)).Review.Blocker);
            Assert.Equal("Schema public does not exist in shop.", Create(source, new PostgresNewTable(false, false)).Review.Blocker);
            Assert.Equal("The table name is longer than PostgreSQL's limit of 63 bytes.", Create(source, table: new string('ж', 32)).Review.Blocker);
            Assert.Null(Create(source, table: new string('ж', 31)).Review.Blocker);
            Assert.Equal("The table name has a character that PostgreSQL doesn't take in a name, or none at all.", Create(source, table: "a" + (char)0).Review.Blocker);
            Assert.Equal("The table name has a character that PostgreSQL doesn't take in a name, or none at all.", Create(source, table: "a" + (char)0xD83D).Review.Blocker);
            Assert.Null(Create(source, table: "\U0001F600").Review.Blocker);
            Assert.Equal("The table name has a character that the database's encoding lacks (LATIN1).", Create(source, table: "ж", encoding: "LATIN1", unwritable: "ж").Review.Blocker);
            Assert.Equal("Column ж: The column name has a character that the database's encoding lacks (LATIN1).", Create(Table(Column("ж", SharedType.Int32)), encoding: "LATIN1", unwritable: "ж").Review.Blocker);
            Assert.Equal("Column ctid: Every table of PostgreSQL has a hidden column of this name, so no other can have it.", Create(Table(Column("ctid", SharedType.Int32))).Review.Blocker);
            Assert.Null(Create(Table(Column("CTID", SharedType.Int32))).Review.Blocker);
            Assert.Null(Create(Table([.. Enumerable.Range(0, 1600).Select(i => Column($"c{i}", SharedType.Int32))])).Review.Blocker);
            Assert.Equal("A table can have at most 1,600 columns in PostgreSQL, and this one has 1,601.", Create(Table([.. Enumerable.Range(0, 1601).Select(i => Column($"c{i}", SharedType.Int32))])).Review.Blocker);
            // The statement is there all the same, for the user to change.
            Assert.StartsWith("CREATE TABLE \"public\".\"\" (", Create(source, table: "").Review.CreateTable);
        }

        [Fact]
        public void A_database_in_another_encoding_can_refuse_a_text()
        {
            var source = Table(Column("t", SharedType.Text(5)), Column("n", SharedType.Int32));

            Assert.Equal([Nul + ", or if a text has a character that the database's encoding lacks (LATIN1)", null], Create(source, encoding: "LATIN1").Review.Columns.Select(column => column.StopsIf));
            Assert.Equal(["a text takes more than 5 bytes, or if " + Nul, null], Create(source, encoding: "SQL_ASCII").Review.Columns.Select(column => column.StopsIf));
        }

        // ---- An existing table ----

        [Theory]
        // Numbers.
        [InlineData("Int64", "integer", "a number is beyond integer")]
        [InlineData("Int16", "bigint", null)]
        [InlineData("Decimal(9,0)", "integer", null)]
        [InlineData("Decimal(10,0)", "integer", "a number is beyond integer")]
        [InlineData("Decimal(3,1)", "integer", "a number isn't whole or is beyond integer")]
        [InlineData("Float64", "integer", "a number isn't whole or is beyond integer", "Fact: A negative zero (-0) is stored as 0.")]
        [InlineData("Boolean", "integer", null)]
        [InlineData("Int32", "numeric(10,0)", null)]
        [InlineData("Int32", "numeric(10,2)", "a number has more than 8 digits before the point")]
        [InlineData("Decimal(10,3)", "numeric(10,2)", "a number has more than 2 digits after the point")]
        [InlineData("Decimal", "numeric(10,2)", "a number has more than 8 digits before the point or more than 2 after it")]
        [InlineData("Decimal(5,2)", "numeric(5,-2)", "numeric(5,-2) can't hold a number exactly")]
        [InlineData("Float64", "numeric", "a number is NaN or infinite", "Fact: A negative zero (-0) is stored as 0.")]
        [InlineData("Float32", "numeric(10,2)", "a number is NaN or infinite, or has more than 8 digits before the point or more than 2 after it", "Fact: A negative zero (-0) is stored as 0.")]
        [InlineData("Boolean", "numeric", "!")]
        [InlineData("Float64", "real", "a number is beyond real or has more digits than real keeps (about 7)")]
        [InlineData("Float32", "double precision", null)]
        [InlineData("Int32", "real", "a number has more digits than real keeps (about 7)")]
        [InlineData("Int32", "double precision", null)]
        [InlineData("Decimal(16,2)", "double precision", "a number has more digits than double precision keeps (about 15)")]
        [InlineData("Int64", "boolean", "a number isn't 0 or 1")]
        // Days and times.
        [InlineData("Date", "timestamp", null, "Fact: The time of day is 00:00:00.")]
        [InlineData("Date", "timestamptz", "!")]
        [InlineData("DateTime(6)", "timestamptz", "!")]
        [InlineData("DateTime(6)", "date", "!")]
        [InlineData("DateTime(6)", "timestamp(3)", "a time has more than 3 digits of a second")]
        [InlineData("DateTime(7)", "timestamp(3)", "a time has more than 3 digits of a second")]
        [InlineData("DateTime(7)", "timestamp", null, Seventh)]
        [InlineData("Instant(6)", "timestamp", null, "Loss: The target's column keeps no offset: the times are stored in UTC.")]
        [InlineData("Instant(6)", "timestamptz(3)", "a time has more than 3 digits of a second", Moment)]
        [InlineData("Time(3)", "time", null)]
        // Texts.
        [InlineData("Text(5)", "varchar(5)", Nul)]
        [InlineData("Text(6)", "varchar(5)", "a text has more than 5 characters, or if " + Nul)]
        [InlineData("Text(5)", "character(5)", Nul, "Fact: PostgreSQL fills shorter texts up with blanks, because the target's column is character(5).")]
        [InlineData("Text(15)", "name", Nul)]
        [InlineData("Text(16)", "name", "a text takes more than 63 bytes, or if " + Nul)]
        [InlineData("Text", "citext", Nul)]
        [InlineData("Json", "text", null)]
        [InlineData("Json", "json", null)]
        [InlineData("Json", "jsonb", "JSON has the character \\u0000 or half of a surrogate pair in a text, or a number beyond numeric", Jsonb)]
        [InlineData("Uuid", "varchar(36)", null, "Fact: The values are written as text.")]
        [InlineData("Uuid", "varchar(35)", "a value has more than 35 characters", "Fact: The values are written as text.")]
        [InlineData("Text", "integer", "a text isn't exactly how a value of integer is written")]
        [InlineData("Text", "timestamptz", "a text isn't exactly how a value of timestamptz is written", Moment)]
        [InlineData("Text", "json", "a text isn't JSON, or if " + Nul)]
        [InlineData("Text", "jsonb", "a text isn't JSON, or if JSON has the character \\u0000 or half of a surrogate pair in a text, or a number beyond numeric, or if " + Nul, Jsonb)]
        [InlineData("Text", "xml", "a text isn't well-formed XML, or if " + Nul, "Fact: PostgreSQL shows the values without their XML declaration.")]
        [InlineData("Text", "mood", "a text isn't one of the values of mood, or if " + Nul)]
        [InlineData("Text", "interval", "PostgreSQL can't read a text as interval, or if " + Nul, "Loss: PostgreSQL reads each text as interval by its own rules: it can round it, shorten it or write it in another way.")]
        // Never.
        [InlineData("Text", "money", "!")]
        [InlineData("Text", "char", "!")]
        [InlineData("Text", "bytea", "!")]
        [InlineData("Binary", "text", "!")]
        [InlineData("Binary", "bytea", null)]
        [InlineData("Int32", "interval", "!")]
        [InlineData("Decimal(5,2)", "money", "!")]
        [InlineData("Json", "mood", "!")]
        [InlineData("Uuid", "integer", "!")]
        public void Each_pair_of_types(string shared, string target, string? stopsIf, params string[] remarks)
        {
            var column = Append(Table(Column("c", Shared(shared))), Target(target)).Review.Columns[0];

            if (stopsIf == "!")
            {
                Assert.Equal([$"Blocks: Its values can't go into the target's column, which is {target}."], Texts(column.Remarks));
                return;
            }
            Assert.Equal(stopsIf, column.StopsIf);
            Assert.Equal(remarks, Texts(column.Remarks));
        }

        [Fact]
        public void A_NULL_can_stop_the_copy_when_the_target_takes_none()
        {
            Assert.Equal("a value is NULL", Append(Table(Column("c", SharedType.Int32)), Target("integer", nullable: false)).Review.Columns[0].StopsIf);
            Assert.Null(Append(Table(Column("c", SharedType.Int32, nullable: false)), Target("integer", nullable: false)).Review.Columns[0].StopsIf);
        }

        [Fact]
        public void Columns_are_matched_by_name_and_else_by_the_only_one_that_differs_in_case()
        {
            var plan = Append(Table(Column("a", SharedType.Int32), Column("B", SharedType.Int32), Column("C", SharedType.Int32), Column("c", SharedType.Int32), Column("D", SharedType.Int32)),
                Target("integer", name: "A"), Target("integer", name: "a"), Target("integer", name: "b"), Target("integer", name: "c"), Target("integer", name: "d"), Target("integer", name: "Ab"));

            Assert.Equal(["a", "b", null, "c", "d"], plan.Review.Columns.Select(column => column.TargetName));
            Assert.Equal(["C"], plan.Review.SkippedColumns);
            Assert.Equal(["a", "B", "c", "D"], plan.Columns.Select(column => column.Source.Name));
            // Two that differ only in case, and none of the same name.
            Assert.Equal(["Id"], Append(Table(Column("Id", SharedType.Int32), Column("x", SharedType.Int32)), Target("integer", name: "ID"), Target("integer", name: "id"), Target("integer", name: "x")).Review.SkippedColumns);
        }

        [Fact]
        public void What_the_target_fills_and_what_it_needs()
        {
            var generated = Target("integer", name: "g");
            generated.IsGenerated = true;
            var needed = Target("integer", nullable: false, name: "needed");
            var filled = Target("integer", nullable: false, name: "filled");
            filled.HasDefault = true;

            var review = Append(Table(Column("id", SharedType.Int32), Column("g", SharedType.Int32)), Target("integer", name: "id"), generated, needed, filled).Review;

            Assert.Equal(["Loss: Not copied: PostgreSQL fills the target's column itself."], Texts(review.Columns[1].Remarks));
            Assert.Empty(review.SkippedColumns);
            Assert.Equal(["Blocks: Column needed of the target takes no NULL and has no default, and no column of the source goes into it."], Texts(review.Remarks));
            Assert.Null(review.CreateTable);
        }

        [Fact]
        public void The_table_itself()
        {
            var review = PostgresTransferSql.Append(Table(Column("c", SharedType.Int32)), new PostgresTransferTarget("public", "t", true, true, true, true, [Target("integer")]), PostgresEncoding.Utf8).Review;

            Assert.Equal(["Blocks: The target's row-level security applies to you, and PostgreSQL's COPY, which writes the rows, doesn't work with it.",
                "Fact: The target has triggers. Those for new rows run, and may change or remove the copied rows or add others.",
                "Fact: The target has rules for INSERT. PostgreSQL doesn't apply them to copied rows."], Texts(review.Remarks));
        }

        [Theory]
        [InlineData("integer", true, true, true)]
        [InlineData("integer", true, false, false)]
        [InlineData("numeric(10,0)", true, true, false)]
        [InlineData("integer", false, false, false)]
        public void A_sequence_that_cannot_be_moved_is_said(string type, bool isNumbered, bool canMove, bool moves)
        {
            var target = Target(type);
            target.Sequence = isNumbered ? 5 : null;
            target.CanMoveSequence = canMove;

            var column = Append(Table(Column("c", SharedType.Int16)), target).Review.Columns[0];

            Assert.Equal(moves, target.MovesSequence);
            Assert.Equal(isNumbered && !moves ? ["Loss: The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken."] : [], Texts(column.Remarks));
        }
    }
}
