namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleTypeTextTests
    {
        [Theory]
        [InlineData("NUMBER", null, null, "NUMBER")]
        [InlineData("NUMBER", null, 0, "NUMBER(*,0)")]
        [InlineData("NUMBER", null, 2, "NUMBER(*,2)")]
        [InlineData("NUMBER", 10, 0, "NUMBER(10)")]
        [InlineData("NUMBER", 10, null, "NUMBER(10)")]
        [InlineData("NUMBER", 10, 2, "NUMBER(10,2)")]
        [InlineData("NUMBER", 5, -2, "NUMBER(5,-2)")]
        [InlineData("FLOAT", 126, null, "FLOAT(126)")]
        public void A_number_is_written_with_what_it_has(string type, int? precision, int? scale, string expected)
            => Assert.Equal(expected, OracleTypeText.Of(new OracleColumnRow { DataType = type, Precision = precision, Scale = scale }));

        [Theory]
        [InlineData("VARCHAR2", "C", "VARCHAR2(20 CHAR)")]
        [InlineData("VARCHAR2", "B", "VARCHAR2(20 BYTE)")]
        [InlineData("CHAR", "B", "CHAR(20 BYTE)")]
        [InlineData("NVARCHAR2", "C", "NVARCHAR2(20)")]
        [InlineData("NCHAR", "C", "NCHAR(20)")]
        public void A_text_says_characters_or_bytes(string type, string used, string expected)
            => Assert.Equal(expected, OracleTypeText.Of(new OracleColumnRow { DataType = type, CharLength = 20, CharUsed = used, DataLength = 80 }));

        [Theory]
        [InlineData("DATE", null, "DATE")]
        [InlineData("TIMESTAMP(9) WITH TIME ZONE", null, "TIMESTAMP(9) WITH TIME ZONE")]
        [InlineData("INTERVAL DAY(3) TO SECOND(4)", null, "INTERVAL DAY(3) TO SECOND(4)")]
        [InlineData("XMLTYPE", "PUBLIC", "XMLTYPE")]
        [InlineData("SDO_GEOMETRY", "MDSYS", "SDO_GEOMETRY")]
        [InlineData("SMOKE_LIST", "SMOKE", "SMOKE.SMOKE_LIST")]
        public void Any_other_type_is_whole_in_the_catalog(string type, string? owner, string expected)
            => Assert.Equal(expected, OracleTypeText.Of(new OracleColumnRow { DataType = type, TypeOwner = owner }));

        [Fact]
        public void A_raw_has_its_bytes() => Assert.Equal("RAW(16)", OracleTypeText.Of(new OracleColumnRow { DataType = "RAW", DataLength = 16 }));
    }
}
