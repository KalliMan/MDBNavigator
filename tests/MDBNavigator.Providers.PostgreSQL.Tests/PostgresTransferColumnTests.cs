using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    // Each value on its way into a column of PostgreSQL: the text for COPY, or why the column can't have it.
    public class PostgresTransferColumnTests
    {
        private static (string? Text, string? Problem) ToCopy(string shared, string target, string? value, string encoding = "UTF8", bool nullable = true)
        {
            var type = PostgresTransferSqlTests.Shared(shared);
            if (value is not null)
            {
                Assert.Equal(value, SharedValue.Read(type, value).Text);
            }
            return new PostgresTransferColumn(PostgresTransferSqlTests.Column("c", type), PostgresTransferSqlTests.Target(target, nullable), new PostgresEncoding(encoding)).ToCopy(value);
        }

        [Theory]
        [InlineData("Boolean", "boolean", "true", "true")]
        [InlineData("Int16", "boolean", "0", "false")]
        [InlineData("Boolean", "bigint", "true", "1")]
        [InlineData("Float64", "integer", "-0", "0")]
        [InlineData("Float64", "bigint", "1E+17", "100000000000000000")]
        [InlineData("Float64", "numeric", "-0", "0")]
        [InlineData("Float64", "numeric(20,18)", "1.5E-10", "0.00000000015")]
        [InlineData("Float64", "numeric", "-1.25E+20", "-125000000000000000000")]
        [InlineData("Decimal(10,2)", "numeric(10,2)", "-99999999.99", "-99999999.99")]
        [InlineData("Decimal", "numeric(3,3)", "0.999", "0.999")]
        [InlineData("Decimal", "numeric(5,-2)", "1234500", "1234500")]
        [InlineData("Decimal", "numeric(5,-2)", "0", "0")]
        [InlineData("Decimal", "numeric(3,5)", "0.00999", "0.00999")]
        [InlineData("Decimal", "numeric(3,5)", "0", "0")]
        [InlineData("Float32", "real", "-0", "-0")]
        [InlineData("Float64", "double precision", "NaN", "NaN")]
        [InlineData("Float64", "real", "-Infinity", "-Infinity")]
        [InlineData("Float64", "real", "0.1", "0.1")]
        [InlineData("Int32", "real", "16777216", "16777216")]
        [InlineData("Binary", "bytea", "00FF", "\\x00FF")]
        [InlineData("Binary", "bytea", "", "\\x")]
        [InlineData("Date", "timestamp", "2026-12-23", "2026-12-23")]
        [InlineData("Time(7)", "time", "23:59:59.9999999", "23:59:59.999999")]
        [InlineData("DateTime(7)", "timestamp(6)", "9999-12-31 23:59:59.9999999", "9999-12-31 23:59:59.999999")]
        [InlineData("DateTime(7)", "timestamp(3)", "2026-12-23 13:45:07.123", "2026-12-23 13:45:07.123")]
        [InlineData("Instant(7)", "timestamptz", "0001-01-01 14:00:00.0000009+14:00", "0001-01-01 14:00:00.000000+14:00")]
        [InlineData("Instant(7)", "timestamp", "9999-12-31 09:59:59.9999999-14:00", "9999-12-31 23:59:59.999999")]
        [InlineData("Instant(0)", "timestamp", "2026-02-01 00:30:00+02:00", "2026-01-31 22:30:00")]
        [InlineData("Text", "varchar(3)", "\U0001F600\U0001F600 ", "\U0001F600\U0001F600 ")]
        [InlineData("Text", "integer", "-7", "-7")]
        [InlineData("Text", "timestamptz", "2026-12-23 13:45:07.5+02:00", "2026-12-23 13:45:07.5+02:00")]
        [InlineData("Text", "interval", "1 day", "1 day")]
        [InlineData("Int32", "text", "7", "7")]
        public void What_goes_in(string shared, string target, string value, string expected)
        {
            Assert.Equal((expected, null), ToCopy(shared, target, value));
        }

        [Theory]
        [InlineData("Int32", "smallint", "-32769", "smallint takes a whole number from -32768 to 32767")]
        [InlineData("Decimal", "integer", "0.5", "integer takes a whole number from -2147483648 to 2147483647")]
        [InlineData("Float64", "bigint", "1E+19", "bigint takes a whole number from -9223372036854775808 to 9223372036854775807")]
        [InlineData("Float64", "numeric", "Infinity", "numeric gets no NaN and no infinite number")]
        [InlineData("Decimal", "numeric(5,-2)", "12345", "numeric(5,-2) can't hold the number exactly")]
        [InlineData("Decimal", "numeric(5,-2)", "12345600", "numeric(5,-2) can't hold the number exactly")]
        [InlineData("Decimal", "numeric(5,-2)", "50", "numeric(5,-2) can't hold the number exactly")]
        [InlineData("Decimal", "numeric(3,5)", "0.01", "numeric(3,5) can't hold the number exactly")]
        [InlineData("Decimal", "numeric(3,5)", "0.000001", "numeric(3,5) can't hold the number exactly")]
        [InlineData("Int32", "real", "16777217", "real keeps about 7 digits and would change the value")]
        [InlineData("Float64", "real", "1E+300", "real keeps about 7 digits and would change the value")]
        [InlineData("Decimal", "boolean", "0.5", "boolean takes true or false, 1 or 0")]
        [InlineData("Text", "text", "a\0", "it has the character U+0000, which PostgreSQL can't store")]
        [InlineData("Text", "interval", "a\0", "it has the character U+0000, which PostgreSQL can't store")]
        [InlineData("Text", "character(2)", "a  ", "it has 3 characters, more than character(2) has room for")]
        [InlineData("Text", "numeric", "1.50", "the text isn't written exactly as a value of the target's type numeric is")]
        [InlineData("Text", "integer", "2147483648", "integer takes a whole number from -2147483648 to 2147483647")]
        [InlineData("Text", "timestamp", "2026-12-23 13:45:07.1234567", "timestamp keeps 6 digits of a second's fraction, and the value has more")]
        public void What_is_refused(string shared, string target, string value, string problem)
        {
            Assert.Equal((null, problem), ToCopy(shared, target, value));
        }

        [Fact]
        public void NULL()
        {
            Assert.Equal((null, null), ToCopy("Int32", "integer", null));
            Assert.Equal((null, "the target's column takes no NULL"), ToCopy("Int32", "integer", null, nullable: false));
        }

        // Only these characters are taken and come back as others, or not at all.
        [Fact]
        public void Encodings()
        {
            Assert.Null(ToCopy("Text", "text", "¦", "UTF8").Problem);
            Assert.Null(ToCopy("Text", "text", "é", "EUC_JP").Problem);
            Assert.Equal("it has a character that the database's encoding lacks (EUC_JP)", ToCopy("Text", "text", "¦", "EUC_JP").Problem);
            Assert.Equal("it has a character that the database's encoding lacks (EUC_JIS_2004)", ToCopy("Text", "text", "\u0085", "EUC_JIS_2004").Problem);
            Assert.Equal("it has 4 bytes, more than varchar(3) has room for", ToCopy("Text", "varchar(3)", "éé", "SQL_ASCII").Problem);
        }

        // The review must say beforehand what can stop the copy, and must not when nothing can.
        [Fact]
        public void The_review_speaks_of_every_refusal()
        {
            var texts = new[] { "true", "false", "0", "1", "-1", "-0", "7.5", "32768", "2147483648", "9223372036854775807", "123456789012345678901234567890", "0.123456789012", "1E+20", "1E-45", "3.4028235E+38", "1.7976931348623157E+308", "5E-324", "NaN", "Infinity",
                "", "a\0", "abcdef", new string('x', 70), "ab    ", "0A0B0C", "2026-12-23", "0001-01-01", "23:59:59.9999999", "12:00:00", "2026-12-23 13:45:07.1234567", "9999-12-31 23:59:59.9999999", "2026-12-23 13:45:07.1234567+02:00",
                "0001-01-01 14:00:00+14:00", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "{\"a\": 1}", new string('9', 2000) + "." + new string('9', 2000) };
            string[] shareds = ["Boolean", "Int16", "Int32", "Int64", "Decimal", "Decimal(5,2)", "Decimal(18,0)", "Decimal(30,12)", "Float32", "Float64", "Text", "Text(3)", "Text(70)", "Binary", "Date", "Time(0)", "Time(7)", "DateTime(3)", "DateTime(7)", "Instant(3)", "Instant(7)", "Uuid", "Json"];
            string[] targets = ["boolean", "smallint", "integer", "bigint", "numeric", "numeric(5,2)", "numeric(12,12)", "numeric(20,0)", "numeric(5,-2)", "numeric(3,5)", "real", "double precision", "text", "varchar(3)", "varchar(25)", "varchar(36)", "character(5)", "name", "citext",
                "bytea", "date", "time", "time(0)", "timestamp", "timestamp(3)", "timestamptz", "timestamptz(0)", "uuid", "json", "jsonb", "xml", "mood", "interval"];
            var refused = 0;
            foreach (var (shared, target, encoding) in from s in shareds from t in targets from e in new[] { "UTF8", "SQL_ASCII", "EUC_JP" } select (s, t, new PostgresEncoding(e)))
            {
                var source = PostgresTransferSqlTests.Column("c", PostgresTransferSqlTests.Shared(shared), nullable: false);
                var into = PostgresTransferSqlTests.Target(target);
                var (never, stopsIf, _) = PostgresTransferSql.Pair(source, into, encoding);
                if (never is not null)
                {
                    continue;
                }
                var column = new PostgresTransferColumn(source, into, encoding);
                foreach (var text in texts.Where(text => SharedValue.Read(source.Type, text).Text == text))
                {
                    var (copied, problem) = column.ToCopy(text);
                    Assert.True((copied is null) != (problem is null));
                    Assert.False(problem is not null && stopsIf is null, $"{shared} into {target}: {text} is refused ({problem}), and the review doesn't say so");
                    refused += problem is null ? 0 : 1;
                }
            }
            Assert.True(refused > 500, $"{refused}");
        }

        [Theory]
        [InlineData("1E+3", "1000")]
        [InlineData("1.2345E+2", "123.45")]
        [InlineData("-1.5E-3", "-0.0015")]
        [InlineData("1.5E+1", "15")]
        [InlineData("12.5", "12.5")]
        [InlineData("-Infinity", null)]
        public void Numbers_without_an_exponent(string number, string? expected) => Assert.Equal(expected, PostgresTransferColumn.PlainDigits(number));

        // The text \N is no NULL, and COPY's own characters stay in their value.
        [Fact]
        public void A_line_of_COPY()
        {
            var line = new StringBuilder();
            PostgresTableImportSql.AppendCopyLine(line, ["\\N", null, "a\tb\r\nc", ToCopy("Binary", "bytea", "5C").Text, "\\."]);
            Assert.Equal("\\\\N\t\\N\ta\\tb\\r\\nc\t\\\\x5C\t\\\\.\n", line.ToString());
        }
    }
}
