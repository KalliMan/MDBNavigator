namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleIdentifierTests
    {
        [Theory]
        [InlineData("FILM", "\"FILM\"")]
        [InlineData("Mixed Case", "\"Mixed Case\"")]
        [InlineData("x'; drop table y; -- ", "\"x'; drop table y; -- \"")]
        [InlineData("é漢🙂\n", "\"é漢🙂\n\"")]
        public void A_name_is_quoted_with_its_case(string name, string expected) => Assert.Equal(expected, OracleIdentifier.Quote(name));

        [Theory]
        [InlineData("")]
        [InlineData("a\"b")]
        [InlineData("a\0b")]
        public void A_name_that_Oracle_cannot_have_is_refused(string name) => Assert.Throws<ArgumentException>(() => OracleIdentifier.Quote(name));

        [Theory]
        [InlineData("FILM", "FILM")]
        [InlineData("A1_$#", "A1_$#")]
        [InlineData("Film", "\"Film\"")]
        [InlineData("1A", "\"1A\"")]
        [InlineData("_A", "\"_A\"")]
        [InlineData("GRÖSSE", "\"GRÖSSE\"")]
        [InlineData("A B", "\"A B\"")]
        [InlineData("A\nB", "\"A\nB\"")]
        // Reserved, and some that aren't and yet mean something else without quotes.
        [InlineData("ORDER", "\"ORDER\"")]
        [InlineData("SYSDATE", "\"SYSDATE\"")]
        [InlineData("BODY", "\"BODY\"")]
        [InlineData("XMLTABLE", "\"XMLTABLE\"")]
        // Words that are fine as names.
        [InlineData("NAME", "NAME")]
        [InlineData("VALUE", "VALUE")]
        [InlineData("TIMESTAMP", "TIMESTAMP")]
        public void A_name_gets_quotes_only_where_it_needs_them(string name, string expected) => Assert.Equal(expected, OracleIdentifier.Write(name));

        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("a\"b")]
        [InlineData("a\0b")]
        public void A_requests_name_that_cannot_be_one_is_refused(string name)
            => Assert.Throws<ArgumentException>(() => OracleIdentifier.WriteInput(name, "table"));

        [Fact]
        public void A_name_in_a_comment_stays_in_its_line() => Assert.Equal("a b  c d e", OracleIdentifier.InComment("a\nb\r\nc\u2028d\u0085e"));

        [Fact]
        public void The_words_are_written_as_names_are_kept()
            => Assert.All(OracleWords.NeedQuotes, word => Assert.Matches("^[A-Z][A-Z0-9_]*$", word));
    }
}
