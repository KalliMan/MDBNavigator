using MDBNavigator.Providers.Abstractions.Queries;
using MySqlConnector;

namespace MDBNavigator.Providers.MySql.Tests
{
    // The table in the spec's "Running scripts", mirroring SqlServerCellValueTests. A MySqlDecimal can't be made outside the driver,
    // so decimal is covered by the API test (MySqlQueryTests).
    public class MySqlCellValueTests
    {
        [Fact]
        public void Nulls_are_null()
        {
            Assert.Null(MySqlCellValue.From(null, MySqlDbType.Int32));
            Assert.Null(MySqlCellValue.From(DBNull.Value, MySqlDbType.Int32));
        }

        [Fact]
        public void Small_integers_stay_numbers()
        {
            Assert.Equal<object?>((byte)255, MySqlCellValue.From((byte)255, MySqlDbType.UByte));
            Assert.Equal<object?>((sbyte)-2, MySqlCellValue.From((sbyte)-2, MySqlDbType.Byte));
            Assert.Equal<object?>((short)-2, MySqlCellValue.From((short)-2, MySqlDbType.Int16));
            Assert.Equal<object?>(3, MySqlCellValue.From(3, MySqlDbType.Int32));
            Assert.Equal<object?>(4_000_000_000u, MySqlCellValue.From(4_000_000_000u, MySqlDbType.UInt32));
        }

        [Fact]
        public void A_bigint_is_text()
        {
            Assert.Equal<object?>("9007199254740993", MySqlCellValue.From(9007199254740993L, MySqlDbType.Int64));
            Assert.Equal<object?>("18446744073709551615", MySqlCellValue.From(ulong.MaxValue, MySqlDbType.UInt64));
        }

        [Fact]
        public void A_float_and_a_double_stay_numbers()
        {
            Assert.Equal<object?>(0.5f, MySqlCellValue.From(0.5f, MySqlDbType.Float));
            Assert.Equal<object?>(0.1, MySqlCellValue.From(0.1, MySqlDbType.Double));
        }

        [Fact]
        public void Text_stays_text()
            => Assert.Equal<object?>("жълт", MySqlCellValue.From("жълт", MySqlDbType.VarChar));

        [Theory]
        [InlineData(2026, 1, 22, "2026-01-22")]
        [InlineData(0, 0, 0, "0000-00-00")]
        [InlineData(2026, 0, 0, "2026-00-00")]
        public void A_date_has_four_digits_for_the_year_and_keeps_the_zero_parts(int year, int month, int day, string expected)
            => Assert.Equal<object?>(expected, MySqlCellValue.From(new MySqlDateTime(year, month, day, 0, 0, 0, 0), MySqlDbType.Date));

        [Theory]
        [InlineData(2026, 1, 22, 15, 19, 1, 785309, "2026-01-22 15:19:01.785309")]
        [InlineData(2026, 1, 22, 15, 19, 1, 100000, "2026-01-22 15:19:01.1")]
        [InlineData(2026, 1, 22, 15, 19, 1, 9, "2026-01-22 15:19:01.000009")]
        [InlineData(2026, 1, 22, 15, 19, 1, 0, "2026-01-22 15:19:01")]
        [InlineData(0, 0, 0, 0, 0, 0, 0, "0000-00-00 00:00:00")]
        public void A_datetime_has_its_date_and_time_and_no_zeros_at_the_end_of_the_fraction(
            int year, int month, int day, int hour, int minute, int second, int microsecond, string expected)
        {
            var value = new MySqlDateTime(year, month, day, hour, minute, second, microsecond);

            Assert.Equal<object?>(expected, MySqlCellValue.From(value, MySqlDbType.DateTime));
            Assert.Equal<object?>(expected, MySqlCellValue.From(value, MySqlDbType.Timestamp));
        }

        [Theory]
        [InlineData("-838:59:59", "-838:59:59")]
        [InlineData("838:59:58.999999", "838:59:58.999999")]
        [InlineData("-00:00:00.000001", "-00:00:00.000001")]
        [InlineData("07:05:09", "07:05:09")]
        [InlineData("100:00:00", "100:00:00")]
        [InlineData("15:19:01.5", "15:19:01.5")]
        public void A_time_goes_past_24_hours_with_a_sign(string timeSpan, string expected)
        {
            var negative = timeSpan.StartsWith('-');
            var parts = timeSpan.TrimStart('-').Split(':');
            var seconds = decimal.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
            var value = new TimeSpan(0, int.Parse(parts[0]), int.Parse(parts[1]), 0).Add(TimeSpan.FromTicks((long)(seconds * TimeSpan.TicksPerSecond)));

            Assert.Equal<object?>(expected, MySqlCellValue.From(negative ? -value : value, MySqlDbType.Time));
        }

        [Fact]
        public void Binary_is_hex_in_upper_case()
        {
            Assert.Equal<object?>("0x0A1B", MySqlCellValue.From(new byte[] { 0x0A, 0x1B }, MySqlDbType.Blob));
            Assert.Equal<object?>("0x", MySqlCellValue.From(Array.Empty<byte>(), MySqlDbType.VarBinary));
        }

        [Fact]
        public void A_vector_is_its_numbers_as_a_JSON_array()
            => Assert.Equal<object?>("[1,2.5,0.1]", MySqlCellValue.From(new ReadOnlyMemory<float>([1f, 2.5f, 0.1f]), MySqlDbType.Vector));

        [Fact]
        public void Type_names_are_MySQLs()
        {
            Assert.Equal("tinyint", MySqlCellValue.TypeName(MySqlDbType.Byte));
            Assert.Equal("smallint unsigned", MySqlCellValue.TypeName(MySqlDbType.UInt16));
            Assert.Equal("mediumint", MySqlCellValue.TypeName(MySqlDbType.Int24));
            Assert.Equal("int", MySqlCellValue.TypeName(MySqlDbType.Int32));
            Assert.Equal("bigint unsigned", MySqlCellValue.TypeName(MySqlDbType.UInt64));
            Assert.Equal("decimal", MySqlCellValue.TypeName(MySqlDbType.NewDecimal));
            Assert.Equal("decimal", MySqlCellValue.TypeName(MySqlDbType.Decimal));
            Assert.Equal("char", MySqlCellValue.TypeName(MySqlDbType.String));
            Assert.All([MySqlDbType.TinyText, MySqlDbType.Text, MySqlDbType.MediumText, MySqlDbType.LongText], type => Assert.Equal("text", MySqlCellValue.TypeName(type)));
            Assert.All([MySqlDbType.TinyBlob, MySqlDbType.Blob, MySqlDbType.MediumBlob, MySqlDbType.LongBlob], type => Assert.Equal("blob", MySqlCellValue.TypeName(type)));
            Assert.Equal("date", MySqlCellValue.TypeName(MySqlDbType.Newdate));
            Assert.Equal("datetime", MySqlCellValue.TypeName(MySqlDbType.DateTime));
            Assert.Equal("json", MySqlCellValue.TypeName(MySqlDbType.JSON));
            Assert.Equal("vector", MySqlCellValue.TypeName(MySqlDbType.Vector));
        }

        [Fact]
        public void Categories_follow_the_type_where_the_clr_type_cant_tell()
        {
            Assert.Equal(DbTypeCategory.Json, MySqlCellValue.CategoryOf(typeof(string), MySqlDbType.JSON));
            Assert.Equal(DbTypeCategory.DateTime, MySqlCellValue.CategoryOf(typeof(MySqlDateTime), MySqlDbType.DateTime));
            Assert.Equal(DbTypeCategory.DateTime, MySqlCellValue.CategoryOf(typeof(MySqlDateTime), MySqlDbType.Date));
            Assert.Equal(DbTypeCategory.DateTime, MySqlCellValue.CategoryOf(typeof(MySqlDateTime), MySqlDbType.Timestamp));
            Assert.Equal(DbTypeCategory.DateTime, MySqlCellValue.CategoryOf(typeof(TimeSpan), MySqlDbType.Time));
            Assert.Equal(DbTypeCategory.Other, MySqlCellValue.CategoryOf(typeof(ReadOnlyMemory<float>), MySqlDbType.Vector));
            Assert.Equal(DbTypeCategory.Number, MySqlCellValue.CategoryOf(typeof(int), MySqlDbType.Int32));
            Assert.Equal(DbTypeCategory.Number, MySqlCellValue.CategoryOf(typeof(decimal), MySqlDbType.NewDecimal));
            Assert.Equal(DbTypeCategory.Text, MySqlCellValue.CategoryOf(typeof(string), MySqlDbType.VarChar));
            Assert.Equal(DbTypeCategory.Binary, MySqlCellValue.CategoryOf(typeof(byte[]), MySqlDbType.Blob));
        }
    }
}
