using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    // COPY's text format, as PostgreSQL writes it with PostgresTransferReader's session settings.
    public class PostgresCopyTextTests
    {
        private static async Task<List<string?[]>> RowsAsync(string text, int bufferChars, params PostgresCopyForm[] forms)
        {
            var copy = new PostgresCopyText(new StringReader(text), forms, bufferChars: bufferChars);
            var rows = new List<string?[]>();
            while (await copy.NextAsync(default) is { } row)
            {
                rows.Add(row);
            }
            Assert.Equal(rows.Count, copy.Rows);
            return rows;
        }

        private static async Task<string?> ValueAsync(string text, PostgresCopyForm form = PostgresCopyForm.Plain)
            => Assert.Single(Assert.Single(await RowsAsync(text + "\n", 1024, form)));

        // Whatever the size of the buffer: a row can end anywhere in it, and be longer.
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(7)]
        [InlineData(1024)]
        public async Task Rows_and_values_are_told_apart(int bufferChars)
        {
            var rows = await RowsAsync("1\tone\t\\N\n2\t\tx\n30\ta longer value\ty\n", bufferChars, PostgresCopyForm.Plain, PostgresCopyForm.Plain, PostgresCopyForm.Plain);

            Assert.Equal([["1", "one", null], ["2", "", "x"], ["30", "a longer value", "y"]], rows);
        }

        [Fact]
        public async Task No_text_is_no_rows() => Assert.Empty(await RowsAsync("", 1024, PostgresCopyForm.Plain));

        [Fact]
        public async Task An_empty_line_is_an_empty_value() => Assert.Equal("", await ValueAsync(""));

        [Theory]
        [InlineData(@"a\tb\nc\rd\\e", "a\tb\nc\rd\\e")]
        [InlineData(@"\b\f\v", "\b\f\v")]
        [InlineData(@"\\N", "\\N")]
        [InlineData(@"\\\\", "\\\\")]
        [InlineData(@"\\n", "\\n")]
        [InlineData(@"end\\", "end\\")]
        [InlineData("😀 ü", "😀 ü")]
        public async Task Escapes_are_undone(string text, string expected) => Assert.Equal(expected, await ValueAsync(text));

        [Theory]
        [InlineData("t", "true")]
        [InlineData("f", "false")]
        public async Task A_boolean_is_a_word(string text, string expected) => Assert.Equal(expected, await ValueAsync(text, PostgresCopyForm.Boolean));

        [Theory]
        [InlineData(@"\\x", "")]
        [InlineData(@"\\x00ff0a", "00FF0A")]
        public async Task Bytes_are_capital_digits_alone(string text, string expected) => Assert.Equal(expected, await ValueAsync(text, PostgresCopyForm.Binary));

        [Theory]
        [InlineData("2026-12-23 13:45:07.5+00", "2026-12-23 13:45:07.5+00:00")]
        // SharedValue refuses these, and the user sees them as PostgreSQL wrote them.
        [InlineData("infinity", "infinity")]
        [InlineData("0044-03-15 12:00:00+00 BC", "0044-03-15 12:00:00+00 BC")]
        public async Task An_offset_gets_its_minutes(string text, string expected) => Assert.Equal(expected, await ValueAsync(text, PostgresCopyForm.Instant));

        [Theory]
        [InlineData("ab  ", "ab")]
        [InlineData("    ", "")]
        [InlineData(" a  ", " a")]
        [InlineData(@"a\t ", "a\t")]
        public async Task A_char_loses_the_blanks_at_its_end(string text, string expected) => Assert.Equal(expected, await ValueAsync(text, PostgresCopyForm.Char));

        [Fact]
        public async Task Another_text_keeps_them() => Assert.Equal(" a  ", await ValueAsync(" a  "));

        // The limit is for the row as COPY writes it, without its line break.
        [Theory]
        [InlineData(4)]
        [InlineData(100)]
        public async Task A_row_over_the_limit_is_refused_with_its_number(int bufferChars)
        {
            var copy = new PostgresCopyText(new StringReader("1234567890\n12345678901\n"), [PostgresCopyForm.Plain], maxRowChars: 10, bufferChars: bufferChars);

            Assert.Equal("1234567890", Assert.Single((await copy.NextAsync(default))!));
            var exception = await Assert.ThrowsAsync<InvalidScriptException>(() => copy.NextAsync(default).AsTask());

            Assert.Equal("Row 2 is too long: as text it has more than 10 characters, the most that a copy to another database type takes in a row (binary data has two a byte).", exception.Message);
        }

        // Neither can come from PostgreSQL. Better an error than a value in the wrong column.
        [Theory]
        [InlineData("1\n")]
        [InlineData("1\t2\t3\n")]
        [InlineData("1\t2")]
        public async Task What_is_no_row_of_the_columns_is_refused(string text)
            => await Assert.ThrowsAsync<InvalidDataException>(() => RowsAsync(text, 1024, PostgresCopyForm.Plain, PostgresCopyForm.Plain));
    }
}
