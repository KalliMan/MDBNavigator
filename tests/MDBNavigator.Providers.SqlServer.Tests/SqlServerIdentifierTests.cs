namespace MDBNavigator.Providers.SqlServer.Tests
{
    public class SqlServerIdentifierTests
    {
        [Theory]
        [InlineData("users", "[users]")]
        [InlineData("Order Items", "[Order Items]")]
        [InlineData("a]b", "[a]]b]")]
        [InlineData("a[b", "[a[b]")]
        [InlineData("it's \"x\"", "[it's \"x\"]")]
        [InlineData("Übersicht 漢", "[Übersicht 漢]")]
        [InlineData("x]; DROP TABLE t; --", "[x]]; DROP TABLE t; --]")]
        public void A_name_is_bracketed_and_its_closing_brackets_doubled(string name, string expected)
        {
            Assert.Equal(expected, SqlServerIdentifier.Quote(name));
        }

        [Fact]
        public void A_qualified_name_quotes_both_parts()
        {
            Assert.Equal("[My]] schema].[t]", SqlServerIdentifier.Qualified("My] schema", "t"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("a\0b")]
        public void An_invalid_name_from_a_request_is_refused(string name)
        {
            var ex = Assert.Throws<ArgumentException>(() => SqlServerIdentifier.QuoteInput(name, "table"));
            Assert.Equal("table", ex.ParamName);
        }

        // A line break in a name would end the comment, and the rest of the name would run as SQL.
        [Fact]
        public void A_name_in_a_comment_stays_on_its_line()
        {
            Assert.Equal("-- [t  DROP TABLE x--] é 🙂", SqlServerIdentifier.InComment("-- [t\r\nDROP TABLE x--] é 🙂"));
            Assert.Equal("a b c d", SqlServerIdentifier.InComment($"a{(char)0x2028}b{(char)0x2029}c{(char)0x85}d"));
        }
    }
}
