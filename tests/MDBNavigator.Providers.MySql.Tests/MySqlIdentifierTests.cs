namespace MDBNavigator.Providers.MySql.Tests
{
    public class MySqlIdentifierTests
    {
        [Theory]
        [InlineData("film", "`film`")]
        [InlineData("Mixed `Case`", "`Mixed ``Case```")]
        [InlineData("a.b", "`a.b`")]
        [InlineData("x`; DROP TABLE y; -- ", "`x``; DROP TABLE y; -- `")]
        [InlineData("back\\slash 'q' \"d\" ?@p", "`back\\slash 'q' \"d\" ?@p`")]
        [InlineData("é漢🙂\n", "`é漢🙂\n`")]
        public void A_name_is_quoted_whole(string name, string expected)
        {
            Assert.Equal(expected, MySqlIdentifier.Quote(name));
            Assert.Equal(expected, MySqlIdentifier.QuoteInput(name, "name"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData("a\0b")]
        public void A_name_from_a_request_must_be_one(string name)
        {
            var exception = Assert.Throws<ArgumentException>(() => MySqlIdentifier.QuoteInput(name, "table"));

            Assert.Equal("table", exception.ParamName);
        }

        [Fact]
        public void What_goes_into_a_comment_stays_on_its_line()
        {
            Assert.Equal("a b c d e f é漢🙂`'", MySqlIdentifier.InComment("a\nb\rc\u0085d\u2028e\u2029f é漢🙂`'"));
        }
    }
}
