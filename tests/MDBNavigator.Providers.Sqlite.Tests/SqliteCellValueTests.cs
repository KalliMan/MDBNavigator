using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public class SqliteCellValueTests
    {
        [Fact]
        public void Integers_that_JavaScript_would_round_are_text()
        {
            Assert.Equal(9007199254740991L, SqliteCellValue.Integer(9007199254740991));
            Assert.Equal(-9007199254740991L, SqliteCellValue.Integer(-9007199254740991));
            Assert.Equal("9007199254740992", SqliteCellValue.Integer(9007199254740992));
            Assert.Equal("-9223372036854775808", SqliteCellValue.Integer(long.MinValue));
        }

        [Fact]
        public void A_blob_is_hex()
        {
            Assert.Equal("0x", SqliteCellValue.Hex([]));
            Assert.Equal("0x00FFA1", SqliteCellValue.Hex([0x00, 0xff, 0xa1]));
        }

        [Fact]
        public void Infinity_is_text()
        {
            Assert.Equal(1.5, SqliteCellValue.Real(1.5));
            Assert.Equal("Infinity", SqliteCellValue.Real(double.PositiveInfinity));
            Assert.Equal("-Infinity", SqliteCellValue.Real(double.NegativeInfinity));
        }

        // The last character that fits has two halves in UTF-16, and stays whole or goes.
        [Theory]
        [InlineData(999, 999)]
        [InlineData(998, 1000)]
        public void A_cut_text_keeps_whole_characters(int letters, int expected)
        {
            var text = System.Text.Encoding.UTF8.GetBytes(new string('a', letters) + "\ud83d\ude00\ud83d\ude00" + new string('é', 5000));
            Assert.Equal(expected, SqliteCellValue.Preview(text).Length);
            Assert.DoesNotContain('\ufffd', SqliteCellValue.Preview(text));
        }

        [Theory]
        [InlineData((int)SqliteCellKinds.Text, "date", DbTypeCategory.Text)]
        [InlineData((int)SqliteCellKinds.Number, "date", DbTypeCategory.Number)]
        [InlineData((int)SqliteCellKinds.Number, "", DbTypeCategory.Number)]
        [InlineData((int)SqliteCellKinds.Blob, "varchar(20)", DbTypeCategory.Binary)]
        // Both kinds, or no value: the declared type, by SQLite's rule and in its order ("charint" is a number).
        [InlineData((int)(SqliteCellKinds.Number | SqliteCellKinds.Text), "varchar(20)", DbTypeCategory.Text)]
        [InlineData((int)(SqliteCellKinds.Number | SqliteCellKinds.Text), "numeric(10,2)", DbTypeCategory.Number)]
        [InlineData(0, "CHARINT", DbTypeCategory.Number)]
        [InlineData(0, "clob", DbTypeCategory.Text)]
        [InlineData(0, "blob", DbTypeCategory.Binary)]
        [InlineData(0, "real", DbTypeCategory.Number)]
        [InlineData(0, "date", DbTypeCategory.Number)]
        [InlineData(0, "", DbTypeCategory.Other)]
        public void A_columns_category_follows_its_values(int kinds, string declaredType, DbTypeCategory expected)
            => Assert.Equal(expected, SqliteCellValue.CategoryOf((SqliteCellKinds)kinds, declaredType));
    }
}
