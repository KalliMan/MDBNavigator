using System.Globalization;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The values in the review script of table edits: as T-SQL text that the server reads back as the same value, also
    // after an editor or the clipboard has changed the script's line breaks.
    public class SqlServerSqlLiteralTests
    {
        [Theory]
        [InlineData("", "N''")]
        [InlineData("plain  ", "N'plain  '")]
        [InlineData("it's 'x'", "N'it''s ''x'''")]
        [InlineData("a\tb\\", "N'a\tb\\'")]
        [InlineData("жā😀", "N'жā😀'")]
        [InlineData("a\r\nb\r\n", "REPLACE(REPLACE(N'a␍␊b␍␊' COLLATE Latin1_General_BIN2, N'␍', NCHAR(13)), N'␊', NCHAR(10))")]
        [InlineData("x\\\n'y", "REPLACE(N'x\\␊''y' COLLATE Latin1_General_BIN2, N'␊', NCHAR(10))")]
        [InlineData("\0a", "REPLACE(N'␀a' COLLATE Latin1_General_BIN2, N'␀', NCHAR(0))")]
        public void A_value_is_written_on_one_line(string value, string expected)
        {
            Assert.Equal(expected, SqlServerSqlLiteral.For(value));
        }

        // A value that has the sign itself gets another one: both must come back as they were.
        [Theory]
        [InlineData("␊\n")]
        [InlineData("\u0085\u2028\u2029\u007F\u0001␦\uE000'")]
        public void The_signs_turn_back_into_exactly_the_value(string value)
        {
            var literal = SqlServerSqlLiteral.For(value);

            Assert.DoesNotContain(literal, c => (char.IsControl(c) && c != '\t') || c is (char)0x2028 or (char)0x2029);
            var text = literal[(literal.IndexOf("N'", StringComparison.Ordinal) + 2)..literal.IndexOf("' COLLATE", StringComparison.Ordinal)].Replace("''", "'");
            foreach (Match replace in Regex.Matches(literal, @", N'(.)', NCHAR\((\d+)\)\)"))
            {
                text = text.Replace(replace.Groups[1].Value[0], (char)int.Parse(replace.Groups[2].Value, CultureInfo.InvariantCulture));
            }
            Assert.Equal(value, text);
        }
    }
}
