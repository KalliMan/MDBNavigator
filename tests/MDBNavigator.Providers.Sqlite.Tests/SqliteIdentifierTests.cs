namespace MDBNavigator.Providers.Sqlite.Tests
{
    public class SqliteIdentifierTests
    {
        [Theory]
        [InlineData("film", "\"film\"")]
        [InlineData("Mixed \"Case\"", "\"Mixed \"\"Case\"\"\"")]
        [InlineData("a.b", "\"a.b\"")]
        [InlineData("x\"; DROP TABLE y; -- ", "\"x\"\"; DROP TABLE y; -- \"")]
        [InlineData("select 'q' `b` [c] é漢\n", "\"select 'q' `b` [c] é漢\n\"")]
        public void A_name_is_quoted_whole(string name, string expected)
        {
            Assert.Equal(expected, SqliteIdentifier.Quote(name));
            Assert.Equal(expected, SqliteIdentifier.QuoteInput(name, "name"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData("a\0b")]
        public void A_name_from_a_request_must_be_one(string name)
        {
            var exception = Assert.Throws<ArgumentException>(() => SqliteIdentifier.QuoteInput(name, "table"));

            Assert.Equal("table", exception.ParamName);
        }

        [Fact]
        public void What_goes_into_a_comment_stays_on_its_line()
        {
            var separators = $"{(char)0x85}{(char)0x2028}{(char)0x2029}";

            Assert.Equal("a b c   é漢\"'", SqliteIdentifier.InComment($"a\nb\rc{separators}é漢\"'"));
        }
    }
}
