using MDBNavigator.Providers.Abstractions.Queries;
using Oracle.ManagedDataAccess.Client;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // The parts of the cell values that need no server (spec, the table of cell values). A reader can't be made without one, so the
    // values themselves are in the API tests (OracleQueryTests).
    public class OracleCellValueTests
    {
        [Theory]
        [InlineData(-44, 0, 0, "-0044-03-15 01:02:03")]
        [InlineData(2026, 123456789, 0, "2026-03-15 01:02:03")]
        [InlineData(2026, 123400000, 4, "2026-03-15 01:02:03.1234")]
        [InlineData(2026, 0, 9, "2026-03-15 01:02:03.000000000")]
        public void A_moment_has_four_digits_for_the_year_and_all_the_digits_of_the_column(int year, int nanosecond, int digits, string expected)
            => Assert.Equal(expected, OracleCellValue.Moment(year, 3, 15, 1, 2, 3, nanosecond, digits));

        [Theory]
        [InlineData("-001 02:03:04.50", -50_000_000, "-001 02:03:04.05")]
        [InlineData("+001 02:03:04.50", 500_000_000, "+001 02:03:04.50")]
        [InlineData("+05 04:03:02.123456789", 123_456_789, "+05 04:03:02.123456789")]
        [InlineData("+05 04:03:02.000000", 0, "+05 04:03:02.000000")]
        [InlineData("+05 04:03:02", 0, "+05 04:03:02")]
        public void The_fraction_of_an_interval_keeps_its_zeros(string drivers, int nanoseconds, string expected)
            => Assert.Equal(expected, OracleCellValue.DaySpan(drivers, nanoseconds));

        [Theory]
        [InlineData(null, -1)]
        [InlineData(100, 1025)]
        [InlineData(65536, 65537)]
        public void A_long_is_asked_for_with_one_more_than_a_cell_can_have(int? maxRowBytes, int expected)
            => Assert.Equal(expected, OracleCellValue.LongFetch(maxRowBytes));

        [Theory]
        [InlineData(OracleDbType.Int32, 9, 0, true)]
        [InlineData(OracleDbType.Int32, 5, -2, true)]
        [InlineData(OracleDbType.Int64, 10, 0, false)]
        [InlineData(OracleDbType.Decimal, 5, 1, false)]
        // NUMBER without limits.
        [InlineData(OracleDbType.Decimal, 0, 127, false)]
        public void Only_a_whole_number_of_at_most_nine_digits_is_a_javascript_number(OracleDbType type, int precision, int scale, bool expected)
            => Assert.Equal(expected, new OracleCellValue.Column("c", type, precision, scale, "").IsSmallNumber);

        [Theory]
        [InlineData(OracleDbType.Int16, 4, 0, null, "Int16", "NUMBER(4)")]
        [InlineData(OracleDbType.Int32, 9, 0, null, "Int32", "NUMBER(9)")]
        [InlineData(OracleDbType.Int64, 18, 0, null, "Int64", "NUMBER(18)")]
        [InlineData(OracleDbType.Decimal, 10, 2, null, "Decimal", "NUMBER(10,2)")]
        [InlineData(OracleDbType.Decimal, 0, 0, null, "Decimal", "NUMBER")]
        [InlineData(OracleDbType.Double, 126, 127, null, "Double", "NUMBER")]
        [InlineData(OracleDbType.Single, 5, -2, null, "Single", "NUMBER(5,-2)")]
        [InlineData(OracleDbType.Byte, 2, 0, null, "Byte", "NUMBER(2)")]
        [InlineData(OracleDbType.BinaryFloat, 0, 0, null, "BinaryFloat", "BINARY_FLOAT")]
        [InlineData(OracleDbType.BinaryDouble, 0, 0, null, "BinaryDouble", "BINARY_DOUBLE")]
        [InlineData(OracleDbType.TimeStamp, 0, 6, null, "TimeStamp", "TIMESTAMP(6)")]
        [InlineData(OracleDbType.TimeStampTZ, 0, 9, null, "TimeStampTZ", "TIMESTAMP(9) WITH TIME ZONE")]
        [InlineData(OracleDbType.TimeStampLTZ, 0, 3, null, "TimeStampLTZ", "TIMESTAMP(3) WITH LOCAL TIME ZONE")]
        [InlineData(OracleDbType.IntervalDS, 3, 9, null, "IntervalDS", "INTERVAL DAY(3) TO SECOND(9)")]
        [InlineData(OracleDbType.IntervalYM, 4, 0, null, "IntervalYM", "INTERVAL YEAR(4) TO MONTH")]
        [InlineData(OracleDbType.LongRaw, 0, 0, null, "LongRaw", "LONG RAW")]
        [InlineData(OracleDbType.NVarchar2, 0, 0, null, "NVarchar2", "NVARCHAR2")]
        [InlineData(OracleDbType.RefCursor, 0, 0, null, "RefCursor", "CURSOR")]
        [InlineData(OracleDbType.Object, 0, 0, "SCOTT.POINT", "Object", "SCOTT.POINT")]
        [InlineData(OracleDbType.Array, 0, 0, "SYS.ODCINUMBERLIST", "Array", "SYS.ODCINUMBERLIST")]
        [InlineData(OracleDbType.Ref, 0, 0, null, "Ref", "OBJECT")]
        [InlineData(OracleDbType.Varchar2, 0, 0, null, "Varchar2", "VARCHAR2")]
        public void A_type_is_written_as_oracle_writes_it(OracleDbType type, int precision, int scale, string? userType, string driversName, string expected)
            => Assert.Equal(expected, OracleCellValue.TypeText(type, precision, scale, userType, driversName));

        [Theory]
        [InlineData(OracleDbType.Byte, DbTypeCategory.Number)]
        [InlineData(OracleDbType.Int16, DbTypeCategory.Number)]
        [InlineData(OracleDbType.Int32, DbTypeCategory.Number)]
        [InlineData(OracleDbType.Int64, DbTypeCategory.Number)]
        [InlineData(OracleDbType.Decimal, DbTypeCategory.Number)]
        [InlineData(OracleDbType.Single, DbTypeCategory.Number)]
        [InlineData(OracleDbType.Double, DbTypeCategory.Number)]
        [InlineData(OracleDbType.BinaryFloat, DbTypeCategory.Number)]
        [InlineData(OracleDbType.BinaryDouble, DbTypeCategory.Number)]
        [InlineData(OracleDbType.Boolean, DbTypeCategory.Boolean)]
        [InlineData(OracleDbType.Date, DbTypeCategory.DateTime)]
        [InlineData(OracleDbType.TimeStamp, DbTypeCategory.DateTime)]
        [InlineData(OracleDbType.TimeStampTZ, DbTypeCategory.DateTime)]
        [InlineData(OracleDbType.TimeStampLTZ, DbTypeCategory.DateTime)]
        [InlineData(OracleDbType.Char, DbTypeCategory.Text)]
        [InlineData(OracleDbType.NChar, DbTypeCategory.Text)]
        [InlineData(OracleDbType.Varchar2, DbTypeCategory.Text)]
        [InlineData(OracleDbType.NVarchar2, DbTypeCategory.Text)]
        [InlineData(OracleDbType.Clob, DbTypeCategory.Text)]
        [InlineData(OracleDbType.NClob, DbTypeCategory.Text)]
        [InlineData(OracleDbType.Long, DbTypeCategory.Text)]
        [InlineData(OracleDbType.XmlType, DbTypeCategory.Text)]
        [InlineData(OracleDbType.Json, DbTypeCategory.Json)]
        [InlineData(OracleDbType.ArrayAsJson, DbTypeCategory.Json)]
        [InlineData(OracleDbType.ObjectAsJson, DbTypeCategory.Json)]
        [InlineData(OracleDbType.Raw, DbTypeCategory.Binary)]
        [InlineData(OracleDbType.LongRaw, DbTypeCategory.Binary)]
        [InlineData(OracleDbType.Blob, DbTypeCategory.Binary)]
        [InlineData(OracleDbType.BFile, DbTypeCategory.Other)]
        [InlineData(OracleDbType.IntervalDS, DbTypeCategory.Other)]
        [InlineData(OracleDbType.RefCursor, DbTypeCategory.Other)]
        [InlineData(OracleDbType.Object, DbTypeCategory.Other)]
        public void A_type_has_its_category(OracleDbType type, object expected)
            => Assert.Equal(expected, OracleCellValue.CategoryOf(type));
    }
}
