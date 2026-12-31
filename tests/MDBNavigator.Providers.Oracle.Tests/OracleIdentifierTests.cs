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
    }
}
