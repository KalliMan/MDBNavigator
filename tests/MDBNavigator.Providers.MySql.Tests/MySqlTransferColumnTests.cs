using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.MySql.Tests
{
    // Each value on its way into a column of MySQL or MariaDB: the text that is sent, or why the column can't have it.
    public class MySqlTransferColumnTests
    {
        private static MySqlTransferColumn Pair(string shared, string target, bool isMariaDb = false, bool nullable = true, string? set = null)
        {
            var server = isMariaDb ? MySqlTransferSqlTests.MariaDb : MySqlTransferSqlTests.MySql;
            return new MySqlTransferColumn(MySqlTransferSqlTests.Column("c", MySqlTransferSqlTests.Shared(shared)), MySqlTransferSqlTests.Target(target, nullable, set: set, server: server), server);
        }

        private static (string? Text, string? Problem) Read(string shared, string target, string? value, bool isMariaDb = false, bool nullable = true)
        {
            if (value is not null)
            {
                Assert.Equal(value, SharedValue.Read(MySqlTransferSqlTests.Shared(shared), value).Text);
            }
            return Pair(shared, target, isMariaDb, nullable).Read(value);
        }

        [Theory]
        [InlineData("Boolean", "tinyint(1)", "true", "1")]
        [InlineData("Boolean", "bit(1)", "false", "0")]
        [InlineData("Boolean", "varchar(5)", "true", "true")]
        [InlineData("Int64", "bigint", "-9223372036854775808", "-9223372036854775808")]
        [InlineData("Decimal(20,0)", "bigint unsigned", "18446744073709551615", "18446744073709551615")]
        [InlineData("Decimal(20,0)", "bit(64)", "18446744073709551615", "18446744073709551615")]
        [InlineData("Float64", "int", "-0", "0")]
        [InlineData("Float64", "bigint", "1E+17", "100000000000000000")]
        [InlineData("Int16", "year", "0", "0")]
        [InlineData("Int16", "year", "1901", "1901")]
        [InlineData("Float64", "decimal(30,20)", "1.5E-10", "0.00000000015")]
        [InlineData("Float64", "decimal(5,0) unsigned", "-0", "0")]
        [InlineData("Decimal", "decimal(3,3)", "0.999", "0.999")]
        [InlineData("Decimal(10,2)", "decimal(10,2)", "-99999999.99", "-99999999.99")]
        // A float as the double it is: "0.1" could become the float next to it.
        [InlineData("Float32", "float", "0.1", "0.10000000149011612")]
        [InlineData("Float64", "double", "-0", "-0")]
        [InlineData("Float64", "float", "0.1", "0.10000000149011612")]
        [InlineData("Float64", "double(10,3)", "0.125", "0.125")]
        [InlineData("Int32", "float", "16777216", "16777216")]
        [InlineData("Date", "date", "0001-01-01", "0001-01-01")]
        [InlineData("Date", "datetime(6)", "2026-01-01", "2026-01-01")]
        [InlineData("DateTime(7)", "datetime(6)", "2026-01-01 23:59:59.9999999", "2026-01-01 23:59:59.999999")]
        [InlineData("Time(7)", "time(6)", "23:59:59.9999999", "23:59:59.999999")]
        [InlineData("DateTime(7)", "datetime(3)", "2026-01-01 00:00:00.125", "2026-01-01 00:00:00.125")]
        [InlineData("Instant(6)", "datetime(6)", "2026-01-01 01:30:00.5+05:30", "2025-12-31 20:00:00.5")]
        [InlineData("Instant(6)", "timestamp(6)", "2026-01-01 01:30:00.5+05:30", "2025-12-31 20:00:00.5")]
        [InlineData("Instant(6)", "timestamp(6)", "2038-01-19 03:14:07.999999+00:00", "2038-01-19 03:14:07.999999")]
        [InlineData("Instant(0)", "varchar(40)", "2026-01-01 01:30:00+05:30", "2026-01-01 01:30:00+05:30")]
        [InlineData("Text", "timestamp", "2026-01-01 01:30:00+05:30", "2025-12-31 20:00:00")]
        [InlineData("Text", "int", "-5", "-5")]
        [InlineData("Text", "varchar(2)", "\U0001F600\U0001F600", "\U0001F600\U0001F600")]
        [InlineData("Text", "varchar(3)", "a  ", "a  ")]
        [InlineData("Text", "enum('a','b')", "b", "b")]
        [InlineData("Text", "set('a','b')", "a,b", "a,b")]
        [InlineData("Text", "set('a','b')", "", "")]
        [InlineData("Binary", "binary(2)", "00FF", "00FF")]
        [InlineData("Binary", "longblob", "", "")]
        [InlineData("Json", "json", "{\"a\":1}", "{\"a\":1}")]
        public void What_goes_in(string shared, string target, string value, string expected) => Assert.Equal((expected, null), Read(shared, target, value));

        [Theory]
        [InlineData("Int32", "tinyint", "128", "tinyint takes a whole number from -128 to 127")]
        [InlineData("Int32", "int unsigned", "-1", "int unsigned takes a whole number from 0 to 4294967295")]
        [InlineData("Int32", "bit(3)", "8", "bit(3) takes a whole number from 0 to 7")]
        [InlineData("Decimal", "int", "0.5", "int takes a whole number from -2147483648 to 2147483647")]
        [InlineData("Float64", "int", "NaN", "int takes a whole number from -2147483648 to 2147483647")]
        [InlineData("Int32", "year", "26", "a year is 0 or from 1901 to 2155")]
        [InlineData("Int32", "year", "1900", "a year is 0 or from 1901 to 2155")]
        [InlineData("Decimal", "decimal(4,2)", "1.005", "decimal(4,2) keeps 2 decimal places, and the value has more")]
        [InlineData("Decimal", "decimal(4,2)", "100", "decimal(4,2) has room for 2 digits before the point, and the value has more")]
        [InlineData("Decimal", "decimal(4,2) unsigned", "-0.01", "decimal(4,2) unsigned takes no negative number")]
        [InlineData("Float64", "decimal(4,2)", "Infinity", "decimal(4,2) has no NaN and no infinite number")]
        [InlineData("Float64", "double", "NaN", "double has no NaN and no infinite number")]
        [InlineData("Float64", "float", "0.123456789", "float keeps about 7 digits and would change the value")]
        [InlineData("Float64", "float", "1E+39", "float keeps about 7 digits and would change the value")]
        [InlineData("Int32", "float", "16777217", "float keeps about 7 digits and would change the value")]
        [InlineData("Int64", "double", "9007199254740993", "double keeps about 15 digits and would change the value")]
        [InlineData("Float64", "double(10,3)", "0.0005", "double(10,3) keeps 3 decimal places, and the value has more")]
        [InlineData("Float64", "float unsigned", "-1", "float unsigned takes no negative number")]
        [InlineData("DateTime(7)", "datetime(3)", "2026-01-01 00:00:00.1234567", "datetime(3) keeps 3 digits of a second's fraction, and the value has more")]
        [InlineData("Time(3)", "time", "10:00:00.5", "time keeps no digits of a second's fraction, and the value has more")]
        [InlineData("Text", "datetime(6)", "2026-01-01 00:00:00.1234567", "datetime(6) keeps 6 digits of a second's fraction, and the value has more")]
        [InlineData("Instant(0)", "timestamp", "1970-01-01 00:00:00+00:00", "a timestamp of MySQL is from 1970-01-01 00:00:01 to 2038-01-19 03:14:07 in UTC")]
        [InlineData("Instant(0)", "timestamp", "2038-01-19 03:14:08+00:00", "a timestamp of MySQL is from 1970-01-01 00:00:01 to 2038-01-19 03:14:07 in UTC")]
        [InlineData("Text", "int", "007", "the text isn't written exactly as a value of the target's type int is")]
        [InlineData("Text", "date", "2026-1-1", "the text isn't written exactly as a value of the target's type date is")]
        [InlineData("Text", "varchar(3)", "ab  ", "it has 4 characters, more than varchar(3) has room for")]
        [InlineData("Text", "char(3)", "a ", "char keeps no blanks at the end of a text")]
        [InlineData("Decimal", "varchar(3)", "1.25", "it has 4 characters, more than varchar(3) has room for")]
        [InlineData("Text", "enum('a','b')", "A", "it isn't one of the column's values, written exactly as they are defined")]
        [InlineData("Text", "enum('a','b')", "1", "it isn't one of the column's values, written exactly as they are defined")]
        [InlineData("Text", "set('a','b')", "b,a", "it isn't one or more of the column's values, each once, in the order in which they are defined")]
        [InlineData("Binary", "binary(2)", "FF", "it has 1 bytes, and binary(2) takes exactly 2")]
        [InlineData("Binary", "varbinary(2)", "FFFFFF", "it has 3 bytes, more than varbinary(2) has room for")]
        public void What_does_not(string shared, string target, string value, string problem) => Assert.Equal((null, problem), Read(shared, target, value));

        [Fact]
        public void Bytes_of_a_text_that_has_a_limit_of_bytes()
        {
            Assert.Null(Read("Text", "tinytext", new string('é', 127) + "a").Problem);
            Assert.Equal("it has 256 bytes, more than tinytext has room for", Read("Text", "tinytext", new string('é', 128)).Problem);
        }

        [Fact]
        public void A_timestamp_of_MariaDb_goes_on_to_2106()
        {
            Assert.Equal(("2106-02-07 06:28:15", null), Read("Instant(0)", "timestamp", "2106-02-07 06:28:15+00:00", isMariaDb: true));
            Assert.Equal("a timestamp of MariaDB is from 1970-01-01 00:00:01 to 2106-02-07 06:28:15 in UTC", Read("Instant(0)", "timestamp", "2106-02-07 06:28:16+00:00", isMariaDb: true).Problem);
            Assert.Equal("2038-01-19 03:14:07", MySqlTransferColumn.TimestampRange(MySqlServerInfo.Parse("11.4.5-MariaDB")).Last);
        }

        // MariaDB refuses a quarter of all bytes in these two places (tried with each).
        [Theory]
        [InlineData("00000000-0000-7f00-8000-000000000000", true)]
        [InlineData("00000000-0000-8000-0000-000000000000", true)]
        [InlineData("00000000-0000-8000-0100-000000000000", false)]
        [InlineData("00000000-0000-ff00-8000-000000000000", false)]
        [InlineData("00000000-0000-ff00-8100-000000000000", true)]
        public void UUIDs_that_MariaDb_takes(string value, bool expected)
        {
            var problem = expected ? null : "MariaDB takes no UUID with 8 to f as its 13th digit and 01 to 80 as its 17th and 18th";
            Assert.Equal((expected ? value : null, problem), Read("Uuid", "uuid", value, isMariaDb: true));
            Assert.Equal((expected ? value : null, problem), Read("Text", "uuid", value, isMariaDb: true));
            Assert.Equal((value, null), Read("Uuid", "char(36)", value));
        }

        [Fact]
        public void NULL()
        {
            Assert.Equal(((string?)null, (string?)null), Read("Int32", "int", null));
            Assert.Equal((null, "the target's column takes no NULL"), Read("Int32", "int", null, nullable: false));
        }

        // Only about another character set than utf8mb4, and about each character once: some sets have even another ~ or \.
        [Fact]
        public void The_server_is_asked_about_characters()
        {
            var column = Pair("Text", "varchar(9)", set: "latin1");

            Assert.Null(Pair("Text", "varchar(9)").Question("ж"));
            Assert.Equal("aж", column.Question("aжaж")?.Text);
            Assert.Equal("the column's character set, latin1, doesn't have one of its characters, or takes it for another one", column.Answered("aж", "a?"));
            Assert.Null(column.Answered("aж", "aж"));
            Assert.Null(column.Question("жa"));
            Assert.Equal("я", column.Question("жя")?.Text);
        }
    }
}
