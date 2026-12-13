namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    public class PostgresSqlLiteralTests
    {
        [Fact]
        public void Null_is_the_NULL_keyword()
            => Assert.Equal("NULL", PostgresSqlLiteral.For(null));

        [Theory]
        [InlineData("abc", "'abc'")]
        [InlineData("", "''")]
        // A quote is doubled.
        [InlineData("it's", "'it''s'")]
        // A backslash switches to the E'' form with the backslash doubled, so it reads the same whatever
        // standard_conforming_strings is.
        [InlineData(@"a\b", @"E'a\\b'")]
        [InlineData(@"a\'b", @"E'a\\''b'")]
        // A line break is kept as it is, inside the literal.
        [InlineData("a\nb", "'a\nb'")]
        public void A_string_is_quoted_as_quote_literal_writes_it(string value, string expected)
            => Assert.Equal(expected, PostgresSqlLiteral.For(value));
    }
}
