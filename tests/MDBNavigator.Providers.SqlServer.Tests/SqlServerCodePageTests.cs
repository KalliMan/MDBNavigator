namespace MDBNavigator.Providers.SqlServer.Tests
{
    // That these are the characters SQL Server has for the bytes was tried against a server with every byte (docs/plans/2.11f-sql-server-reads.md).
    public class SqlServerCodePageTests
    {
        [Theory]
        [InlineData(1250, "B3F3", "łó")]
        [InlineData(1252, "80E4", "€ä")]
        [InlineData(1251, "DFFF", "Яя")]
        [InlineData(874, "A1", "ก")]
        [InlineData(932, "93FA967B", "日本")]
        [InlineData(936, "C4E3", "你")]
        [InlineData(949, "B0A1", "가")]
        [InlineData(950, "A741", "你")]
        [InlineData(65001, "F09F9880C3BC", "😀ü")]
        [InlineData(65001, "", "")]
        // The same character with a second code, which .NET's own strict decoding refuses.
        [InlineData(932, "81E6FA5B8790", "∵∵≒")]
        // ? and the middle dot by their own codes are no replacements.
        [InlineData(932, "3F8145", "?・")]
        [InlineData(65001, "EFBFBD3F", "\uFFFD?")]
        public void Whole_characters(int codePage, string bytes, string expected)
            => Assert.Equal((expected, true), SqlServerCodePage.Of(codePage).Decode(Convert.FromHexString(bytes)));

        [Theory]
        [InlineData(65001, "41FF42")]
        [InlineData(65001, "41C3")]
        [InlineData(932, "418130")]
        [InlineData(932, "4181")]
        [InlineData(936, "418130")]
        [InlineData(949, "418130")]
        [InlineData(950, "418130")]
        public void Bytes_that_are_no_character(int codePage, string bytes)
        {
            var (text, isWhole) = SqlServerCodePage.Of(codePage).Decode(Convert.FromHexString(bytes));

            Assert.False(isWhole);
            Assert.StartsWith("A", text);
        }

        // A byte that Windows has no character for is a control character, there and in SQL Server.
        [Theory]
        [InlineData(1250)]
        [InlineData(1251)]
        [InlineData(1252)]
        [InlineData(1253)]
        [InlineData(1254)]
        [InlineData(1255)]
        [InlineData(1256)]
        [InlineData(1257)]
        [InlineData(1258)]
        [InlineData(874)]
        [InlineData(437)]
        [InlineData(850)]
        public void Every_byte_of_a_code_page_of_one_byte_is_a_character(int codePage)
        {
            var (text, isWhole) = SqlServerCodePage.Of(codePage).Decode(Enumerable.Range(0, 256).Select(value => (byte)value).ToArray());

            Assert.True(isWhole);
            Assert.Equal(256, text.Length);
        }
    }
}
