namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleSqlLiteralTests
    {
        private static string For(string value, bool national = false, bool large = false, bool isUnicode = true) => OracleSqlLiteral.For(value, national, large, isUnicode);

        [Theory]
        [InlineData("it's", "'it''s'")]
        [InlineData("Größe 😀", "'Größe 😀'")]
        [InlineData("a\\b&c", "'a\\b&c'")]
        [InlineData("a\r\nb", "'a' || CHR(13) || CHR(10) || 'b'")]
        [InlineData("\t", "CHR(9)")]
        [InlineData("\0", "CHR(0)")]
        [InlineData("a\u2028", "'a' || TO_CHAR(UNISTR('\\2028'))")]
        [InlineData("\u0085", "TO_CHAR(UNISTR('\\0085'))")]
        public void A_text_is_one_literal_and_what_an_editor_would_change_is_a_code(string value, string expected) => Assert.Equal(expected, For(value));

        [Fact]
        public void A_national_text_is_written_as_one()
        {
            Assert.Equal("N'Ā' || NCHR(10)", For("Ā\n", national: true));
            // The script's own text goes through the server's character set.
            Assert.Equal("N'a' || UNISTR('\\0100\\D83D\\DE00')", For("aĀ😀", national: true, isUnicode: false));
        }

        [Fact]
        public void A_large_text_is_made_of_CLOBs_that_are_short_enough_to_be_joined_as_texts()
        {
            Assert.Equal("TO_CLOB('a')", For("a", large: true));
            Assert.Equal("TO_NCLOB(N'a')", For("a", national: true, large: true));
            Assert.Equal("TO_CLOB(CHR(10) || 'x')", For("\nx", large: true));
            Assert.Equal($"TO_CLOB('{new string('x', 1000)}' || '{new string('x', 300)}')", For(new string('x', 1300), large: true));
            Assert.Equal($"TO_CLOB('{new string('x', 1000)}') || TO_CLOB('{new string('x', 1000)}')", For(new string('x', 2000), large: true));
        }

        // Nowhere between the two halves of a character.
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void A_long_text_is_cut_between_characters(int before)
        {
            var pieces = For(new string('x', before) + string.Concat(Enumerable.Repeat("😀", 1500)), large: true).Split(" || ");

            Assert.All(pieces, piece => Assert.True(piece.Count(char.IsHighSurrogate) == piece.Count(char.IsLowSurrogate) && !char.IsLowSurrogate(piece[piece.IndexOf('\'') + 1])));
            Assert.Equal(1500, pieces.Sum(piece => piece.Count(char.IsHighSurrogate)));
            Assert.All(pieces, piece => Assert.True(piece.Length <= OracleSqlLiteral.MaxPiece + "TO_CLOB('')".Length));
        }
    }
}
