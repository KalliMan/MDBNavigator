using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // What a declared type and its values become on the way to another database type.
    public class SqliteSourceColumnTests
    {
        private static SqliteSourceColumn Column(string type, bool isStrict = false) => new(new SqliteEditColumn("c", type, SqliteEditValue.AffinityOf(type, isStrict)), isStrict);

        // A long is an integer, a double a real number, bytes are a blob.
        internal static SqliteValue Value(object value) => value switch
        {
            long integer => new(SqliteValueKind.Integer, Integer: integer),
            double real => new(SqliteValueKind.Real, Real: real),
            string text => new(SqliteValueKind.Text, Text: text),
            _ => new(SqliteValueKind.Blob, Bytes: (byte[])value)
        };

        [Theory]
        [InlineData("INTEGER", "Int64")]
        [InlineData("unsigned big int", "Int64")]
        [InlineData("int(11)", "Int64")]
        [InlineData("INT8", "Int64")]
        [InlineData("BOOLEAN", "Boolean")]
        [InlineData("bit", "Boolean")]
        [InlineData("DOUBLE PRECISION", "Float64")]
        [InlineData("float(8)", "Float64")]
        [InlineData("decimal(10,2)", "Decimal(10,2)")]
        [InlineData("NUMERIC ( 5 )", "Decimal(5,0)")]
        [InlineData("NUM", "Decimal")]
        [InlineData("numeric(2,5)", "Decimal")]
        [InlineData("decimal(2000)", "Decimal")]
        [InlineData("money", "Decimal")]
        [InlineData("varchar(20)", "Text(20)")]
        [InlineData("NATIVE CHARACTER(70)", "Text(70)")]
        [InlineData("nvarchar2(5)", "Text(5)")]
        [InlineData("varchar(0)", "Text")]
        [InlineData("varchar(max)", "Text")]
        [InlineData("varchar(99999999999)", "Text")]
        [InlineData("CLOB", "Text")]
        [InlineData("BLOB", "Binary")]
        [InlineData("varbinary(16)", "Binary(16)")]
        [InlineData("date", "Date")]
        [InlineData("DATETIME", "DateTime(7)")]
        [InlineData("datetime2(3)", "DateTime(7)")]
        [InlineData("timestamp without time zone", "DateTime(7)")]
        [InlineData("timestamp(6) with time zone", "Instant(7)")]
        [InlineData("timestamptz", "Instant(7)")]
        [InlineData("DateTimeOffset", "Instant(7)")]
        [InlineData("time(6)", "Time(7)")]
        [InlineData("uniqueidentifier", "Uuid")]
        [InlineData("json", "Json")]
        // Not what a part of the word says.
        [InlineData("", null)]
        [InlineData("POINT", null)]
        [InlineData("interval", null)]
        [InlineData("ENUM('a','b')", null)]
        [InlineData("STRING", null)]
        [InlineData("time with time zone", null)]
        [InlineData("ANY", null)]
        public void The_shared_type(string declared, string? expected)
        {
            Assert.Equal(expected, SqliteSourceColumn.TypeOf(declared, false)?.ToString());
            var shared = Column(declared).Shared;
            Assert.Equal((expected is null, expected ?? "Text", expected is null ? 1 : 0), (shared.IsAsText, shared.Type.ToString(), shared.Remarks.Count));
            Assert.NotNull(shared.StopsIf);
        }

        // Looked at, some of these would take minutes.
        [Theory]
        [InlineData("(", 900_000)]
        [InlineData("timestamp ", 90_000)]
        [InlineData("int ", 251)]
        public void A_very_long_type_says_nothing(string part, int count)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var column = Column(string.Concat(Enumerable.Repeat(part, count))).Shared;
            Assert.Equal((true, 101), (column.IsAsText, column.SourceType.Length));
            Assert.InRange(clock.ElapsedMilliseconds, 0, 1000);
        }

        [Fact]
        public void A_strict_table_keeps_its_word()
        {
            Assert.All(new[] { "INT", "REAL", "BLOB" }, type => Assert.Null(Column(type, true).Shared.StopsIf));
            Assert.Equal("a value isn't valid UTF-8", Column("TEXT", true).Shared.StopsIf);
            Assert.True(Column("ANY", true).Shared.IsAsText);
        }

        [Fact]
        public void The_row_s_number()
        {
            var shared = new SqliteSourceColumn(new SqliteEditColumn("id", "INTEGER", SqliteAffinity.Integer) { KeyPosition = 1, IsRowNumber = true }, false).Shared;
            Assert.Equal((false, 1, true), (shared.IsNullable, shared.KeyPosition!.Value, shared.IsNumbered));
            Assert.Null(shared.StopsIf);
            shared = new SqliteSourceColumn(new SqliteEditColumn("id", "TEXT", SqliteAffinity.Text) { KeyPosition = 1 }, false).Shared;
            Assert.Equal((true, 1, false), (shared.IsNullable, shared.KeyPosition!.Value, shared.IsNumbered));
        }

        public static TheoryData<string, object, string?, string?> Values => new()
        {
            { "int", long.MinValue, "-9223372036854775808", null },
            { "int", 1.5, null, "it isn't a whole number" },
            { "int", 1e19, null, "it is beyond the whole numbers of 64 bits" },
            { "int", "x", null, "it is a text, in a column of the type int" },
            { "int", new byte[] { 1 }, null, "it is a blob, in a column of the type int" },
            { "boolean", 1L, "true", null },
            { "boolean", "FALSE", "false", null },
            { "boolean", 2L, null, "it is a number other than 0 and 1" },
            { "boolean", "yes", null, "it is a text, in a column of the type boolean" },
            { "real", 0.1, "0.1", null },
            { "real", double.PositiveInfinity, "Infinity", null },
            { "real", "n/a", null, "it is a text, in a column of the type real" },
            { "decimal(10,2)", 5L, "5", null },
            { "decimal(10,2)", 12.5, "12.5", null },
            { "decimal(10,2)", 0.30000000000000004, null, "it has more than 2 digits after the point" },
            { "decimal(10,2)", "12,50", null, "it is a text, in a column of the type decimal(10,2)" },
            { "numeric", 1.5e-7, "0.00000015", null },
            { "numeric", 1.25e20, "125000000000000000000", null },
            { "numeric", -1.5e-7, "-0.00000015", null },
            { "numeric", double.NegativeInfinity, null, "it is an infinite number, in a column of the type numeric" },
            { "varchar(3)", "ab😀", "ab😀", null },
            { "varchar(3)", "abcd", null, "it has more than 3 characters" },
            { "text", "a\0b", "a\0b", null },
            { "text", new byte[] { 1 }, null, "it is a blob, in a column of the type text" },
            { "varbinary(2)", new byte[] { 0, 255 }, "00FF", null },
            { "varbinary(2)", new byte[] { 0, 255, 1 }, null, "it has more than 2 bytes" },
            { "blob", "text", null, "it is a text, in a column of the type blob" },
            { "date", "2024-01-31", "2024-01-31", null },
            { "date", "2024-01-31 00:00:00.000", "2024-01-31", null },
            { "date", "2024-01-31T10:00", null, "it has a time of day or a time zone, and the column is for dates" },
            { "date", "31.01.2024", null, "it isn't a date written as 2024-01-31" },
            { "date", "2024-02-30", null, "it isn't a date from 0001-01-01 to 9999-12-31" },
            { "date", 1706659200L, null, "it is a number, in a column of the type date" },
            { "date", 2460340.5, null, "it is a number, in a column of the type date" },
            { "datetime", "2024-01-31T13:45:06.1200000", "2024-01-31 13:45:06.12", null },
            { "datetime", "2024-01-31 13:45", "2024-01-31 13:45:00", null },
            { "datetime", "2024-01-31", "2024-01-31 00:00:00", null },
            { "datetime", "2024-01-31 13:45:00Z", null, "it has a time zone, and the column's type has none" },
            { "datetime", "2024-01-31 13:45:00.12345678", null, "it has more than 7 digits of a second" },
            { "timestamptz", "2024-01-31T13:45:00Z", "2024-01-31 13:45:00+00:00", null },
            { "timestamptz", "2024-01-31 13:45:00.5 +02:00", "2024-01-31 13:45:00.5+02:00", null },
            { "timestamptz", "2024-01-31 13:45:00", null, "it has no time zone, and the column's type has one" },
            { "time", "13:45", "13:45:00", null },
            { "time", "25:00:00", null, "it isn't a time from 00:00:00 to 23:59:59.9999999" },
            { "uuid", "0F8FAD5B-D9CB-469F-A165-70867728950E", "0f8fad5b-d9cb-469f-a165-70867728950e", null },
            { "json", "{\"a\": 1}", "{\"a\": 1}", null },
            { "json", 5L, "5", null },
            { "json", "{", null, "it isn't valid JSON" },
            { "", 5L, "5", null },
            { "", 5.0, "5.0", null },
            { "", double.PositiveInfinity, "Infinity", null },
            { "", "007", "007", null },
            { "", new byte[] { 1 }, null, "it is a blob, in a column of the type no type" },
            { "string", 7L, "7", null },
        };

        [Theory]
        [MemberData(nameof(Values))]
        public void A_value(string type, object value, string? text, string? problem)
        {
            Assert.Equal((text, problem), Column(type).Read(Value(value)));
            // The contract of ITableTransferSource: the text comes back unchanged.
            if (text is not null)
            {
                Assert.Equal((text, null), SharedValue.Read(Column(type).Shared.Type, text));
            }
        }

        [Fact]
        public void NULL_and_a_text_that_is_not_UTF_8()
        {
            Assert.Equal((null, null), Column("int").Read(null));
            Assert.Equal((null, "it is a text whose bytes aren't valid UTF-8"), Column("text").Read(new SqliteValue(SqliteValueKind.InvalidText, Bytes: [0x61, 0xe9])));
        }

        [Fact]
        public void What_is_left_out_or_added_is_said()
        {
            var day = Column("date");
            day.Read(Value("2024-01-31"));
            Assert.Null(day.Note);
            day.Read(Value("2024-01-31 00:00:00"));
            Assert.Equal("Column c: Some of the dates had the time 00:00:00, which is left out.", day.Note!.Text);
            var moment = Column("datetime");
            moment.Read(Value("2024-01-31"));
            Assert.Equal("Column c: Some of the values were dates without a time. It is 00:00:00 now.", moment.Note!.Text);
        }

        [Fact]
        public void A_value_in_a_message()
        {
            Assert.Equal("x'01'", SqliteSourceColumn.Shown(Value(new byte[] { 1 })));
            Assert.Equal("x'" + new string('0', 120) + "'…", SqliteSourceColumn.Shown(Value(new byte[1000])));
            Assert.Equal("a", SqliteSourceColumn.Shown(Value("a")));
        }
    }
}
