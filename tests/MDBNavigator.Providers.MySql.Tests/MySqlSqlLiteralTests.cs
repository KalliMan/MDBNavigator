namespace MDBNavigator.Providers.MySql.Tests
{
    // The review script's texts: the same in every sql_mode, and nothing an editor changes.
    public class MySqlSqlLiteralTests
    {
        [Theory]
        [InlineData("", "''")]
        [InlineData("abc", "'abc'")]
        [InlineData("it's", "'it''s'")]
        [InlineData("\"`;--/*", "'\"`;--/*'")]
        [InlineData("Größe 😀", "'Größe 😀'")]
        public void A_plain_text_is_one_literal(string value, string literal) => Assert.Equal(literal, MySqlSqlLiteral.For(value));

        [Theory]
        [InlineData("a\\b", "CONCAT('a', CHAR(92 USING utf8mb4), 'b')")]
        [InlineData("\\", "CHAR(92 USING utf8mb4)")]
        [InlineData("a\r\nb", "CONCAT('a', CHAR(13, 10 USING utf8mb4), 'b')")]
        [InlineData("\0", "CHAR(0 USING utf8mb4)")]
        [InlineData("x\u2028", "CONCAT('x', CHAR(226, 128, 168 USING utf8mb4))")]
        [InlineData("'\t'", "CONCAT('''', CHAR(9 USING utf8mb4), '''')")]
        [InlineData("\u001a\u0085", "CHAR(26, 194, 133 USING utf8mb4)")]
        public void Backslashes_and_control_characters_are_bytes(string value, string literal) => Assert.Equal(literal, MySqlSqlLiteral.For(value));
    }
}
