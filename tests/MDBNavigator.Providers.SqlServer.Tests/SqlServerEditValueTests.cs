using static MDBNavigator.Providers.SqlServer.Tests.SqlServerEditColumns;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // What the Edit Data tab takes for each type: the value exactly as it was typed, or a refusal. Never another value.
    public class SqlServerEditValueTests
    {
        private static string Saved(SqlServerEditColumn column, string value)
        {
            var (text, problem) = SqlServerEditValue.Read(column, value);
            Assert.True(problem is null, problem);
            return text!;
        }

        private static string Problem(SqlServerEditColumn column, string value)
        {
            var (text, problem) = SqlServerEditValue.Read(column, value);
            Assert.True(problem is not null, $"Taken as {text}");
            return problem!;
        }

        [Theory]
        [InlineData("tinyint", "255", "255")]
        [InlineData("smallint", " -32768 ", "-32768")]
        [InlineData("int", "+007", "7")]
        [InlineData("bigint", "-9223372036854775808", "-9223372036854775808")]
        [InlineData("bit", "True", "1")]
        [InlineData("bit", "0", "0")]
        [InlineData("uniqueidentifier", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "6F9619FF-8B86-D011-B42D-00C04FC964FF")]
        [InlineData("date", "2026-01-22", "2026-01-22")]
        public void A_value_of_the_type_is_taken(string type, string value, string saved)
        {
            Assert.Equal(saved, Saved(Column(type), value));
        }

        // Each of these SQL Server would convert to something without a word, or read by the session's language.
        [Theory]
        [InlineData("int", "")]
        [InlineData("int", "-")]
        [InlineData("int", "1.0")]
        [InlineData("int", "2147483648")]
        [InlineData("tinyint", "-1")]
        [InlineData("money", "")]
        [InlineData("money", "1,5")]
        [InlineData("money", "$1")]
        [InlineData("float", "")]
        [InlineData("float", "1,5")]
        [InlineData("bit", "2")]
        [InlineData("bit", "")]
        [InlineData("date", "")]
        [InlineData("date", "01/02/2026")]
        [InlineData("date", "2026-02-30")]
        [InlineData("datetime", "10:00")]
        [InlineData("datetime", "20260122")]
        [InlineData("uniqueidentifier", "6F9619FF-8B86-D011-B42D-00C04FC964FF and more")]
        public void What_SQL_Server_would_reinterpret_is_refused(string type, string value)
        {
            Assert.DoesNotContain("and more", Problem(Column(type), value));
        }

        [Theory]
        [InlineData("5", "5.00")]
        [InlineData("-.5", "-0.50")]
        [InlineData("0012345678.10", "12345678.10")]
        [InlineData("1.2300", "1.23")]
        [InlineData("-0", "0.00")]
        public void A_decimal_is_written_with_the_columns_scale(string value, string saved)
        {
            Assert.Equal(saved, Saved(Column("decimal", precision: 10, scale: 2), value));
        }

        [Fact]
        public void A_decimal_that_would_be_rounded_or_is_too_large_is_refused()
        {
            var column = Column("decimal", precision: 10, scale: 2);

            Assert.Contains("keeps 2 decimal places", Problem(column, "1.234"));
            Assert.Contains("room for 8 digits before the point", Problem(column, "123456789"));
            Assert.Contains("no decimal places", Problem(Column("decimal", precision: 5), "1.5"));
            Assert.Contains("keeps 4 decimal places", Problem(Column("money"), "1.00001"));
            Assert.Equal("12345678901234567890123456789012345678", Saved(Column("decimal", precision: 38), "12345678901234567890123456789012345678"));
        }

        [Theory]
        [InlineData("float", "0.1", "0.1")]
        [InlineData("float", "1.50e3", "1500")]
        [InlineData("float", "-1E-5", "-1.0000000000000001E-005")]
        // With all 17 digits: SQL Server reads each of these as the number next to it when it is written as typed.
        [InlineData("float", "3333333333333333.5", "3.3333333333333335E+015")]
        [InlineData("float", "7E22", "7.0000000000000004E+022")]
        [InlineData("float", "38215114941865100", "3.8215114941865104E+016")]
        [InlineData("real", "0.1", "0.1")]
        [InlineData("real", "16777216", "1.67772160E+007")]
        public void A_float_keeps_its_exact_number(string type, string value, string saved)
        {
            Assert.Equal(saved, Saved(Column(type), value));
        }

        [Theory]
        [InlineData("float", "0.12345678901234567890")]
        [InlineData("float", "9007199254740993")]
        [InlineData("float", "1e400")]
        [InlineData("float", "1e-320")]
        [InlineData("real", "16777217")]
        [InlineData("real", "1e-40")]
        public void A_number_that_a_float_would_change_is_refused(string type, string value)
        {
            Assert.NotEmpty(Problem(Column(type), value));
        }

        [Theory]
        [InlineData("datetime", 0, "2026-01-22 10:11:12.003", "2026-01-22 10:11:12.003")]
        [InlineData("datetime", 0, "2026-01-22", "2026-01-22 00:00:00.000")]
        [InlineData("smalldatetime", 0, "2026-01-22 10:11:00", "2026-01-22 10:11:00")]
        [InlineData("datetime2", 3, "2026-01-22T9:11", "2026-01-22 09:11:00.000")]
        [InlineData("datetime2", 0, "2026-01-22 10:11:12", "2026-01-22 10:11:12")]
        [InlineData("datetimeoffset", 7, "2026-01-22 10:11:12.5 +02:00", "2026-01-22 10:11:12.5000000 +02:00")]
        [InlineData("datetimeoffset", 0, "2026-01-22 10:11:12Z", "2026-01-22 10:11:12 +00:00")]
        [InlineData("time", 2, "9:05:07.1", "09:05:07.10")]
        public void A_date_and_time_is_written_in_the_one_form_no_setting_changes(string type, int scale, string value, string saved)
        {
            Assert.Equal(saved, Saved(Column(type, scale: scale), value));
        }

        [Theory]
        [InlineData("datetime", 0, "2026-01-22 10:11:12.004", "steps")]
        [InlineData("datetime", 0, "2026-01-22 10:11:12.0031", "steps")]
        [InlineData("smalldatetime", 0, "2026-01-22 10:11:12", "no seconds")]
        [InlineData("datetime2", 3, "2026-01-22 10:11:12.1234", "3 digits")]
        [InlineData("datetime2", 7, "2026-01-22 10:11:12 +02:00", "offset would be lost")]
        [InlineData("datetimeoffset", 7, "2026-01-22 10:11:12", "needs its offset")]
        [InlineData("datetimeoffset", 7, "2026-01-22 10:11:12 +15:00", "needs its offset")]
        [InlineData("time", 0, "10:11:12.5", "no digits")]
        [InlineData("time", 0, "24:00", "is written like")]
        public void A_date_and_time_that_would_lose_something_is_refused(string type, int scale, string value, string problem)
        {
            Assert.Contains(problem, Problem(Column(type, scale: scale), value));
        }

        [Fact]
        public void A_text_is_kept_as_it_is_or_refused_when_it_is_too_long()
        {
            // nvarchar(5): its length is in bytes.
            var unicode = Column("nvarchar", maxLength: 10);
            Assert.Equal(" ж\r\n ", Saved(unicode, " ж\r\n "));
            // SQL Server would cut blanks at the end without a word.
            Assert.Contains("6 characters, more than nvarchar(5)", Problem(unicode, "abcde "));
            Assert.Equal("", Saved(unicode, ""));
            Assert.Equal(new string('x', 5000), Saved(Column("nvarchar", maxLength: -1), new string('x', 5000)));

            var ansi = Column("varchar", maxLength: 5);
            Assert.Contains("more than varchar(5)", Problem(ansi, "abcde "));
            // How many bytes these take, and whether the column has them, only the server knows.
            Assert.True(SqlServerEditValue.NeedsCodePageCheck(ansi, "жжж"));
            Assert.False(SqlServerEditValue.NeedsCodePageCheck(ansi, "abc"));
            Assert.False(SqlServerEditValue.NeedsCodePageCheck(unicode, "жжж"));
            Assert.Null(SqlServerEditValue.CodePageProblem(ansi, 5, sameText: true));
            Assert.Contains("6 bytes, more than varchar(5)", SqlServerEditValue.CodePageProblem(ansi, 6, sameText: true));
            Assert.Contains("character set (collation Cyrillic_General_CI_AS)", SqlServerEditValue.CodePageProblem(ansi, 1, sameText: false));
        }

        [Fact]
        public void A_column_without_padding_takes_no_blanks_at_the_end()
        {
            Assert.Contains("ANSI_PADDING OFF", Problem(Column("varchar", maxLength: 10, padded: false), "a "));
        }

        // The catalog says 0 for every text column, whatever the setting was; text keeps the blanks.
        [Fact]
        public void A_text_column_keeps_blanks_at_the_end_although_the_catalog_says_it_is_not_padded()
        {
            Assert.Equal("a ", Saved(Column("text", padded: false), "a "));
        }

        [Theory]
        [InlineData("sql_variant")]
        [InlineData("vector")]
        [InlineData("geography")]
        [InlineData("a type of a later version")]
        public void A_type_that_is_not_listed_takes_nothing(string type)
        {
            Assert.NotEmpty(Problem(Column(type), "1"));
            Assert.NotNull(Column(type).Column.ReadOnly);
        }
    }
}
