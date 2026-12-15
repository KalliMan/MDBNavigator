using MDBNavigator.Providers.Abstractions.TableImport;
using static MDBNavigator.Providers.SqlServer.Tests.SqlServerEditColumns;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // Which text of a file's value SQL Server gets, and which values are refused. What SQL Server makes of the text is in
    // SqlServerCsvImportTests.
    public class SqlServerImportColumnTests
    {
        private static SqlServerImportColumn New(ImportColumnType type) => new("c", type);
        private static SqlServerImportColumn Existing(string type, int maxLength = 0, int precision = 0, int scale = 0, bool padded = true)
            => new(Column(type, maxLength, precision, scale, padded));

        [Theory]
        [InlineData(ImportColumnType.Text, "nvarchar(max)")]
        [InlineData(ImportColumnType.Jsonb, "nvarchar(max)")]
        [InlineData(ImportColumnType.Integer, "int")]
        [InlineData(ImportColumnType.BigInt, "bigint")]
        [InlineData(ImportColumnType.Numeric, "decimal(38,10)")]
        [InlineData(ImportColumnType.Boolean, "bit")]
        [InlineData(ImportColumnType.Date, "date")]
        [InlineData(ImportColumnType.Timestamp, "datetime2(7)")]
        [InlineData(ImportColumnType.TimestampTz, "datetimeoffset(7)")]
        [InlineData(ImportColumnType.Uuid, "uniqueidentifier")]
        public void A_new_column_has_the_widest_type_of_its_kind(ImportColumnType type, string expected)
        {
            Assert.Equal(expected, New(type).Target.Type);
            Assert.Equal((null, null), New(type).Read(null));
        }

        [Theory]
        [InlineData(ImportColumnType.Integer, " +5 ", "5")]
        [InlineData(ImportColumnType.Integer, "-0", "0")]
        [InlineData(ImportColumnType.Integer, "0", "0")]
        [InlineData(ImportColumnType.Numeric, "0.5", "0.5")]
        [InlineData(ImportColumnType.Numeric, ".5", "0.5")]
        [InlineData(ImportColumnType.Numeric, "-1.50", "-1.5")]
        [InlineData(ImportColumnType.Numeric, "1.5e3", "1500")]
        [InlineData(ImportColumnType.Numeric, "-12.5E-3", "-0.0125")]
        [InlineData(ImportColumnType.Numeric, "0e999", "0")]
        [InlineData(ImportColumnType.Boolean, " Yes", "1")]
        [InlineData(ImportColumnType.Boolean, "off", "0")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-02 03:04z", "2024-01-02 03:04:00.0000000 +00:00")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-02 03:04:05+01", "2024-01-02 03:04:05.0000000 +01:00")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-02T03:04:05.5 -0130", "2024-01-02 03:04:05.5000000 -01:30")]
        [InlineData(ImportColumnType.Text, " 007\r\n", " 007\r\n")]
        [InlineData(ImportColumnType.Text, "", "")]
        public void A_value_is_written_as_SQL_Server_reads_it_exactly(ImportColumnType type, string value, string expected)
            => Assert.Equal((expected, null), New(type).Read(value));

        [Theory]
        [InlineData(ImportColumnType.Integer, "00")]
        [InlineData(ImportColumnType.Integer, "-01")]
        [InlineData(ImportColumnType.BigInt, "+359888123456")]
        [InlineData(ImportColumnType.Numeric, "01.5")]
        [InlineData(ImportColumnType.Integer, "")]
        [InlineData(ImportColumnType.Numeric, "")]
        [InlineData(ImportColumnType.Numeric, "1 000")]
        [InlineData(ImportColumnType.Numeric, "NaN")]
        [InlineData(ImportColumnType.Numeric, "1e38")]
        [InlineData(ImportColumnType.Numeric, "1e-39")]
        [InlineData(ImportColumnType.Boolean, "2")]
        [InlineData(ImportColumnType.Date, "2024-02-30")]
        [InlineData(ImportColumnType.Date, "2024-1-2")]
        [InlineData(ImportColumnType.Date, "2024-01-02 00:00")]
        [InlineData(ImportColumnType.Timestamp, "2024-01-02 24:00")]
        [InlineData(ImportColumnType.Timestamp, "2024-01-02 03:04 PM")]
        [InlineData(ImportColumnType.Timestamp, "2024-01-02 03:04z")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-02 +01")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-02 03:04+15")]
        public void A_value_that_the_new_column_would_lose_or_change_is_refused(ImportColumnType type, string value)
        {
            var (text, problem) = New(type).Read(value);
            Assert.Null(text);
            Assert.EndsWith(". Choose nvarchar(max) for the column to keep its values as they are", problem);
        }

        // money and smallmoney have a decimal's digits, but not all its numbers; the edge itself is in, one step beyond is out.
        [Theory]
        [InlineData("money", "922337203685477.5807", true)]
        [InlineData("money", "922337203685477.5808", false)]
        [InlineData("money", "-922337203685477.5808", true)]
        [InlineData("money", "-922337203685477.5809", false)]
        [InlineData("money", "9.2233720368547759E14", false)]
        [InlineData("smallmoney", "214748.3647", true)]
        [InlineData("smallmoney", "214748.3648", false)]
        [InlineData("smallmoney", "-214748.3648", true)]
        [InlineData("smallmoney", "-214748.3649", false)]
        [InlineData("smallmoney", "300000", false)]
        public void Money_takes_what_the_server_takes_and_not_a_number_more(string type, string value, bool isTaken)
        {
            var (text, problem) = Existing(type).Read(value);
            Assert.Equal(isTaken, problem is null);
            Assert.Equal(isTaken, text is not null);
            if (!isTaken)
            {
                Assert.StartsWith($"{type} takes numbers from ", problem);
            }
        }

        // The moment in UTC must be in the years 1 to 9999, whatever offset it is written with.
        [Theory]
        [InlineData("0001-01-01 14:00 +14:00", true)]
        [InlineData("0001-01-01 13:59:59.9999999 +14:00", false)]
        [InlineData("0001-01-01 00:00 +00:00", true)]
        [InlineData("0001-01-01 00:00 -14:00", true)]
        [InlineData("0001-01-01 00:00 +14:00", false)]
        [InlineData("0001-01-01 00:00+01", false)]
        [InlineData("9999-12-31 21:59:59.9999999 -02:00", true)]
        [InlineData("9999-12-31 22:00 -02:00", false)]
        [InlineData("9999-12-31 23:00 -02:00", false)]
        [InlineData("9999-12-31 23:59:59.9999999Z", true)]
        [InlineData("9999-12-31 23:59:59.9999999 -00:01", false)]
        [InlineData("9999-12-31 00:00 +14:00", true)]
        public void A_datetimeoffset_has_its_moment_in_UTC_in_the_years_1_to_9999(string value, bool isTaken)
        {
            foreach (var column in new[] { New(ImportColumnType.TimestampTz), Existing("datetimeoffset", scale: 7) })
            {
                var (text, problem) = column.Read(value);
                Assert.Equal(isTaken, problem is null);
                Assert.Equal(isTaken, text is not null);
                if (!isTaken)
                {
                    Assert.Contains("datetimeoffset(7) takes moments whose time in UTC (the time minus the offset) is in the years 1 to 9999", problem);
                }
            }
        }

        [Fact]
        public void A_new_decimal_column_grows_with_its_values_and_never_loses_a_digit()
        {
            var column = New(ImportColumnType.Numeric);
            foreach (var (value, type) in new[]
            {
                ("1.5", "decimal(38,10)"), (new string('9', 28), "decimal(38,10)"), (new string('9', 30), "decimal(38,8)"), ("0.12345678", "decimal(38,8)")
            })
            {
                Assert.Null(column.Read(value).Problem);
                Assert.Equal(type, column.Target.Type);
            }
            Assert.StartsWith("with this value the column needs more than the 38 digits", column.Read("0.123456789").Problem);
            Assert.Equal("decimal(38,8)", column.Target.Type);

            column = New(ImportColumnType.Numeric);
            Assert.Equal(("0." + new string('3', 38), null), column.Read("0." + new string('3', 38)));
            Assert.Equal("decimal(38,38)", column.Target.Type);
        }

        [Fact]
        public void An_existing_column_takes_what_it_holds_exactly()
        {
            Assert.Equal(("7", null), Existing("int").Read("007"));
            Assert.Equal(("1000.00", null), Existing("decimal", precision: 9, scale: 2).Read("1e3"));
            Assert.Equal(("0x0a", null), Existing("varbinary", -1).Read(" 0x0a "));
            Assert.Equal(("1753-01-01 00:00:00.000", null), Existing("datetime").Read("1753-01-01"));
            Assert.Equal("the column takes no NULL, and the file has no value here", new SqlServerImportColumn(new SqlServerEditColumn(Row("c", "int", key: 1))).Read(null).Problem);
            // No advice about another type: the column has the one it has.
            Assert.Equal("int takes a whole number from -2147483648 to 2147483647", Existing("int").Read("x").Problem);
            Assert.Equal("datetime takes dates from 1753-01-01 to 9999-12-31", Existing("datetime").Read("1752-12-31 23:59").Problem);
            Assert.Equal("binary(2) takes exactly 2 bytes, and the value has 3", Existing("binary", 2).Read("0x000000").Problem);
            Assert.Null(Existing("image", 16, padded: false).Read("0x00").Problem);
            Assert.Null(Existing("text", 16, padded: false).Read("a ").Problem);
        }
    }
}
