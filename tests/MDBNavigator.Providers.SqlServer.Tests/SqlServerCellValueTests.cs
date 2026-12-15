using Microsoft.Data.SqlTypes;
using System.Data.SqlTypes;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The table in the spec's "Results and cell values", mirroring JsonCellValueTests.
    public class SqlServerCellValueTests
    {
        [Fact]
        public void Nulls_are_null()
        {
            Assert.Null(SqlServerCellValue.From(null));
            Assert.Null(SqlServerCellValue.From(DBNull.Value));
            Assert.Null(SqlServerCellValue.From(SqlDecimal.Null));
            Assert.Null(SqlServerCellValue.From(SqlString.Null));
        }

        [Fact]
        public void Small_integers_stay_numbers()
        {
            Assert.Equal<object?>((byte)255, SqlServerCellValue.From((byte)255));
            Assert.Equal<object?>((short)-2, SqlServerCellValue.From((short)-2));
            Assert.Equal<object?>(3, SqlServerCellValue.From(3));
        }

        [Fact]
        public void A_bigint_is_text()
        {
            Assert.Equal<object?>("9007199254740993", SqlServerCellValue.From(9007199254740993L));
        }

        [Fact]
        public void A_decimal_is_text_with_its_scale()
        {
            Assert.Equal<object?>("1.50", SqlServerCellValue.From(new SqlDecimal(1.50m)));
            Assert.Equal<object?>("-0.05", SqlServerCellValue.From(new SqlDecimal(-0.05m)));
        }

        [Fact]
        public void A_decimal_of_38_digits_is_kept_whole()
        {
            var value = SqlDecimal.Parse("12345678901234567890123456789012.123456");

            Assert.Equal<object?>("12345678901234567890123456789012.123456", SqlServerCellValue.From(value));
        }

        [Theory]
        [InlineData("12.34", "12.34")]
        [InlineData("12.3400", "12.34")]
        [InlineData("2171.2942", "2171.2942")]
        [InlineData("-1.5", "-1.50")]
        [InlineData("0", "0.00")]
        public void Money_has_two_to_four_decimals(string value, string expected)
        {
            Assert.Equal<object?>(expected, SqlServerCellValue.From(new SqlMoney(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture))));
        }

        [Fact]
        public void Floats_stay_numbers()
        {
            Assert.Equal<object?>(0.1f, SqlServerCellValue.From(0.1f));
            Assert.Equal<object?>(0.1d, SqlServerCellValue.From(0.1d));
        }

        [Fact]
        public void A_bit_is_a_boolean()
        {
            Assert.Equal<object?>(true, SqlServerCellValue.From(true));
        }

        [Fact]
        public void A_date_has_no_time()
        {
            Assert.Equal<object?>("2026-01-22", SqlServerCellValue.From(new DateOnly(2026, 1, 22)));
        }

        [Fact]
        public void A_time_drops_the_trailing_zeros_of_its_fraction()
        {
            Assert.Equal<object?>("15:19:01.7853", SqlServerCellValue.From(new TimeSpan(0, 15, 19, 1).Add(TimeSpan.FromTicks(7_853_000))));
            Assert.Equal<object?>("15:19:01", SqlServerCellValue.From(new TimeSpan(15, 19, 1)));
        }

        [Fact]
        public void A_datetime_has_the_layout_of_a_PostgreSQL_timestamp()
        {
            Assert.Equal<object?>("2026-01-22 15:19:01.785", SqlServerCellValue.From(new DateTime(2026, 1, 22, 15, 19, 1, 785)));
            Assert.Equal<object?>("2026-01-22 15:19:00", SqlServerCellValue.From(new DateTime(2026, 1, 22, 15, 19, 0)));
        }

        [Fact]
        public void A_datetimeoffset_keeps_its_offset()
        {
            var value = new DateTimeOffset(2026, 1, 22, 15, 19, 1, 785, TimeSpan.FromHours(1));

            Assert.Equal<object?>("2026-01-22 15:19:01.785 +01:00", SqlServerCellValue.From(value));
        }

        [Fact]
        public void A_uniqueidentifier_is_upper_case()
        {
            Assert.Equal<object?>("6F9619FF-8B86-D011-B42D-00C04FD430C8", SqlServerCellValue.From(Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fd430c8")));
        }

        [Fact]
        public void Text_stays_text()
        {
            Assert.Equal<object?>("жълт", SqlServerCellValue.From("жълт"));
        }

        [Fact]
        public void Binary_is_upper_case_hex_with_0x()
        {
            Assert.Equal<object?>("0x0A1B", SqlServerCellValue.From(new byte[] { 0x0A, 0x1B }));
            Assert.Equal<object?>("0x", SqlServerCellValue.From(Array.Empty<byte>()));
        }

        // sql_variant is read with GetSqlValue, which gives SqlTypes for some base types: each follows its type's rule.
        [Fact]
        public void A_sql_variant_follows_the_rule_of_the_type_it_holds()
        {
            Assert.Equal<object?>("5", SqlServerCellValue.From(new SqlInt64(5)));
            Assert.Equal<object?>(7, SqlServerCellValue.From(new SqlInt32(7)));
            Assert.Equal<object?>("x", SqlServerCellValue.From(new SqlString("x")));
            Assert.Equal<object?>("12.34", SqlServerCellValue.From(new SqlMoney(12.34m)));
            Assert.Equal<object?>("2026-01-22 15:19:01.787", SqlServerCellValue.From(new SqlDateTime(new DateTime(2026, 1, 22, 15, 19, 1, 787))));
            Assert.Equal<object?>("0x0A", SqlServerCellValue.From(new SqlBinary([0x0A])));
            Assert.Equal<object?>(true, SqlServerCellValue.From(SqlBoolean.True));
            Assert.Equal<object?>("6F9619FF-8B86-D011-B42D-00C04FD430C8", SqlServerCellValue.From(new SqlGuid("6f9619ff-8b86-d011-b42d-00c04fd430c8")));
        }

        [Fact]
        public void Json_is_its_text_and_a_vector_its_JSON_array()
        {
            Assert.Equal<object?>("{\"a\":1}", SqlServerCellValue.From(new SqlJson("{\"a\":1}")));
            Assert.Equal<object?>("[1,2.5]", SqlServerCellValue.From(new SqlVector<float>(new float[] { 1f, 2.5f })));
        }
    }
}
