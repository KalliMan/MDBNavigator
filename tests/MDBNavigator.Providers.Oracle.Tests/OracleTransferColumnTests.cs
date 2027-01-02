using MDBNavigator.Providers.Abstractions.TableTransfer;
using Oracle.ManagedDataAccess.Client;
using static MDBNavigator.Providers.Oracle.Tests.OracleTransferSqlTests;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // Each value on its way into a column of Oracle: what is sent, or why the column can't have it.
    public class OracleTransferColumnTests
    {
        private static OracleTransferColumn Pair(string shared, string target, bool nullable = true, OracleSession? session = null)
            => new(Column("C", Shared(shared)), OracleTableCopySqlTests.Column("C", target, isNullable: nullable), session ?? Unicode);

        private static (object? Value, string? Problem) Read(string shared, string target, string? value, bool nullable = true, OracleSession? session = null)
        {
            if (value is not null)
            {
                Assert.Equal(value, SharedValue.Read(Shared(shared), value).Text);
            }
            return Pair(shared, target, nullable, session).Read(value);
        }

        [Theory]
        [InlineData("Boolean", "NUMBER(1)", "true", "1")]
        [InlineData("Boolean", "VARCHAR2(5 CHAR)", "false", "false")]
        [InlineData("Int64", "NUMBER(19)", "-9223372036854775808", "-9223372036854775808")]
        [InlineData("Decimal(10,2)", "NUMBER(10,2)", "-99999999.99", "-99999999.99")]
        [InlineData("Decimal(5,0)", "NUMBER(3,-2)", "12300", "12300")]
        [InlineData("Float64", "NUMBER", "1E+17", "100000000000000000")]
        [InlineData("Float64", "NUMBER", "-0", "0")]
        [InlineData("Int32", "FLOAT(10)", "1230000", "1230000")]
        [InlineData("Text", "NUMBER(5,2)", "-5.5", "-5.5")]
        [InlineData("Date", "DATE", "0001-01-01", "0001-01-01 00:00:00")]
        [InlineData("Date", "TIMESTAMP(6)", "2026-01-01", "2026-01-01 00:00:00.0")]
        [InlineData("DateTime(7)", "TIMESTAMP(7)", "9999-12-31 23:59:59.9999999", "9999-12-31 23:59:59.9999999")]
        [InlineData("DateTime(7)", "DATE", "2026-01-01 01:02:03", "2026-01-01 01:02:03")]
        [InlineData("Instant(6)", "TIMESTAMP(6) WITH TIME ZONE", "2026-01-01 01:30:00.5-05:30", "2026-01-01 01:30:00.5 -05:30")]
        [InlineData("Instant(6)", "TIMESTAMP(6)", "2026-01-01 01:30:00.5+05:30", "2025-12-31 20:00:00.5")]
        // Oracle's calendar was another one then, so the app makes the UTC.
        [InlineData("Instant(6)", "TIMESTAMP(6)", "1500-03-01 01:00:00+02:00", "1500-02-28 23:00:00.0")]
        [InlineData("Text", "TIMESTAMP(6) WITH TIME ZONE", "2026-01-01 01:30:00+05:30", "2026-01-01 01:30:00.0 +05:30")]
        [InlineData("Text", "VARCHAR2(4 BYTE)", "\U0001F600", "\U0001F600")]
        [InlineData("Text", "VARCHAR2(1 CHAR)", "\U0001F600", "\U0001F600")]
        [InlineData("Text", "NVARCHAR2(2)", "\U0001F600", "\U0001F600")]
        [InlineData("Text", "VARCHAR2(4 CHAR)", "a  ", "a  ")]
        [InlineData("Text", "CLOB", " ", " ")]
        [InlineData("Text", "INTERVAL YEAR(2) TO MONTH", "+01-06", "+1-06")]
        [InlineData("Uuid", "VARCHAR2(36 CHAR)", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "6f9619ff-8b86-d011-b42d-00c04fc964ff")]
        [InlineData("Json", "CLOB", "{\"a\":1,\"a\":2}", "{\"a\":1,\"a\":2}")]
        // Empty: NULL.
        [InlineData("Text", "CLOB", "", null)]
        [InlineData("Binary", "RAW(3)", "", null)]
        [InlineData("Text", "CLOB", null, null)]
        public void What_the_server_is_given(string shared, string target, string? value, string? expected) => Assert.Equal(((object?)expected, (string?)null), Read(shared, target, value));

        [Fact]
        public void Numbers_and_bytes_go_as_what_they_are()
        {
            Assert.Equal(0.1f, Read("Float32", "BINARY_FLOAT", "0.1").Value);
            // The double with the float's value, not the one of its short text.
            Assert.Equal((double)0.1f, Read("Float32", "BINARY_DOUBLE", "0.1").Value);
            Assert.Equal(0.1f, Read("Float64", "BINARY_FLOAT", "0.1").Value);
            Assert.Equal(double.NaN, Read("Float64", "BINARY_DOUBLE", "NaN").Value);
            Assert.Equal(float.NegativeInfinity, Read("Float32", "BINARY_FLOAT", "-Infinity").Value);
            Assert.Equal(7d, Read("Int32", "BINARY_DOUBLE", "7").Value);
            Assert.Equal(true, Read("Int32", "BOOLEAN", "1").Value);
            Assert.Equal(false, Read("Text", "BOOLEAN", "false").Value);
            Assert.Equal(new byte[] { 0, 255 }, Read("Binary", "RAW(2)", "00FF").Value);
            Assert.Equal(Array.Empty<byte>(), Read("Binary", "BLOB", "").Value);
        }

        [Theory]
        [InlineData("Int32", "NUMBER(4)", "10000", "it has more digits than NUMBER(4) keeps")]
        [InlineData("Decimal(5,2)", "NUMBER(5,1)", "1.25", null)]
        [InlineData("Int32", "NUMBER(3,-2)", "150", null)]
        [InlineData("Float64", "NUMBER", "NaN", "NUMBER has no NaN and no infinite number")]
        [InlineData("Float64", "NUMBER", "1E+200", null)]
        [InlineData("Int32", "FLOAT(10)", "12345678", null)]
        [InlineData("Int32", "BINARY_FLOAT", "16777217", null)]
        [InlineData("Float64", "BINARY_FLOAT", "0.123456789", null)]
        [InlineData("Int32", "BOOLEAN", "2", "a boolean takes only the numbers 0 and 1")]
        [InlineData("Text", "NUMBER(5)", "1e3", "the text isn't written exactly as a value of the target's type NUMBER(5) is")]
        [InlineData("Text", "NUMBER(5)", " 1", "the text isn't written exactly as a value of the target's type NUMBER(5) is")]
        [InlineData("Text", "BOOLEAN", "TRUE", "the text isn't written exactly as a value of the target's type BOOLEAN is")]
        [InlineData("Text", "DATE", "2026-01-01", "the text isn't written exactly as a value of the target's type DATE is")]
        [InlineData("DateTime(7)", "DATE", "2026-01-01 00:00:00.5", null)]
        [InlineData("DateTime(7)", "TIMESTAMP(3)", "2026-01-01 00:00:00.0001", null)]
        [InlineData("Date", "DATE", "1582-10-10", null)]
        [InlineData("Instant(0)", "TIMESTAMP(0) WITH TIME ZONE", "2026-01-01 00:00:00-13:00", null)]
        [InlineData("Binary", "RAW(1)", "0001", "it has 2 bytes, more than RAW(1) has room for")]
        [InlineData("Text", "VARCHAR2(2 CHAR)", "abc", "it has 3 characters, more than VARCHAR2(2 CHAR) has room for")]
        [InlineData("Text", "NVARCHAR2(1)", "\U0001F600", "it has 2 characters, more than NVARCHAR2(1) has room for")]
        [InlineData("Text", "VARCHAR2(3 BYTE)", "\U0001F600", "it has 4 bytes, and VARCHAR2(3 BYTE) has room for 3")]
        [InlineData("Text", "CHAR(3 CHAR)", "a ", "CHAR keeps no blanks at the end of a text")]
        [InlineData("Text", "JSON", "{1}", null)]
        [InlineData("Json", "JSON", "{\"a\":[{\"b\":1,\"b\":2}]}", "a name comes twice in an object of it, which Oracle's JSON doesn't take")]
        [InlineData("Text", "INTERVAL YEAR(2) TO MONTH", "18 months", null)]
        public void What_the_column_cannot_keep_is_refused(string shared, string target, string value, string? problem)
        {
            var (sent, why) = Read(shared, target, value);

            Assert.Null(sent);
            Assert.NotNull(why);
            Assert.True(problem is null || problem == why, why);
            // A clause, without the value: TransferValueException adds both.
            Assert.False(value.Length > 3 && why.Contains(value, StringComparison.Ordinal), why);
            Assert.False(why.EndsWith('.'));
        }

        [Fact]
        public void A_column_that_takes_no_NULL_says_so()
        {
            Assert.Equal("the target's column takes no NULL", Read("Int32", "NUMBER", null, nullable: false).Problem);
            Assert.Equal("it is empty, which is NULL to Oracle, and the target's column takes no NULL", Read("Text", "CLOB", "", nullable: false).Problem);
        }

        // In Oracle's old UTF8 an emoji has six bytes. Those of another set only the server can count.
        [Fact]
        public void Bytes_are_counted_in_the_servers_character_set()
        {
            Assert.Equal("it has 6 bytes, and VARCHAR2(5 BYTE) has room for 5", Read("Text", "VARCHAR2(5 BYTE)", "\U0001F600", session: Unicode with { Charset = "UTF8" }).Problem);
            Assert.Null(Read("Text", "VARCHAR2(5 BYTE)", "äöüäö", session: Western).Problem);
            Assert.NotNull(Read("Text", "VARCHAR2(5 BYTE)", "äöüäö").Problem);
        }

        [Fact]
        public void Values_are_written_as_texts_that_the_server_converts()
        {
            Assert.Equal(":p", Pair("Text", "VARCHAR2(5 CHAR)").Write.Value);
            Assert.Contains(":p", Pair("Date", "DATE").Write.Value);
            Assert.StartsWith("TO_DATE(", Pair("Date", "DATE").Write.Value);
            Assert.Equal((OracleDbType.Long, true, true), (Pair("Json", "JSON").Write.Type, Pair("Json", "JSON").Write.IsLarge, Pair("Json", "JSON").Write.IsJson));
            Assert.Equal(OracleDbType.NVarchar2, Pair("Text", "NCLOB").Write.Type);
            Assert.True(Pair("Text", "VARCHAR2(5 CHAR)", session: Western).Write.InServerSet);
        }

        [Theory]
        [InlineData("{}", false)]
        [InlineData("[1,1,\"a\",\"a\"]", false)]
        [InlineData("{\"a\":{\"a\":1},\"A\":2,\"b\":{\"a\":1}}", false)]
        [InlineData("{\"a\":1,\"\\u0061\":2}", true)]
        [InlineData("[[{\"x\":0},{\"x\":0,\"y\":[],\"x\":0}]]", true)]
        [InlineData("not JSON", false)]
        public void A_name_that_comes_twice_in_an_object_is_found(string json, bool isFound) => Assert.Equal(isFound, OracleTransferJson.Problem(json) is not null);

        // Large ones behind the others, and of those JSON first.
        [Fact]
        public void The_order_of_a_statement()
        {
            OracleWrite Of(OracleCopyForm form) => OracleTableCopySql.Write(form, form.ToString(), false, Unicode);
            OracleWrite[] writes = [Of(OracleCopyForm.LargeText), Of(OracleCopyForm.Number), Of(OracleCopyForm.Json), Of(OracleCopyForm.LargeBinary), Of(OracleCopyForm.Text), Of(OracleCopyForm.Json)];

            Assert.Equal([1, 4, 2, 5, 0, 3], OracleWrite.InOrder(writes));
        }
    }
}
