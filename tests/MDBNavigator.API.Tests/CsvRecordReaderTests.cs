using MDBNavigator.Workbench.Application.CsvImport;
using System.Text;

namespace MDBNavigator.API.Tests
{
    // The CSV reader (Import CSV): pure, no database.
    public class CsvRecordReaderTests
    {
        private static async Task<List<string[]>> ReadAll(string text, char delimiter = ',', bool cut = false)
            => await ReadAll(new StringReader(text), delimiter, cut);

        private static async Task<List<string[]>> ReadAll(TextReader text, char delimiter = ',', bool cut = false)
        {
            var reader = new CsvRecordReader(text, delimiter, cut);
            var records = new List<string[]>();
            while (await reader.ReadAsync() is { } record)
            {
                records.Add(record);
            }
            return records;
        }

        private static async Task<CsvFormatException> Fails(string text, bool cut = false)
            => await Assert.ThrowsAsync<CsvFormatException>(() => ReadAll(text, ',', cut));

        [Fact]
        public async Task Records_are_split_at_the_delimiter()
        {
            var records = await ReadAll("a,b,c\n1,2,3\n");
            Assert.Equal(2, records.Count);
            Assert.Equal(["a", "b", "c"], records[0]);
            Assert.Equal(["1", "2", "3"], records[1]);
        }

        [Fact]
        public async Task Another_delimiter_is_used_as_given()
        {
            var records = await ReadAll("a;b,c\n", ';');
            Assert.Equal(["a", "b,c"], records[0]);
        }

        [Fact]
        public async Task A_quoted_value_can_hold_the_delimiter()
        {
            var records = await ReadAll("\"a,b\",c\n");
            Assert.Equal(["a,b", "c"], records[0]);
        }

        [Fact]
        public async Task A_doubled_quote_inside_quotes_is_one_quote()
        {
            var records = await ReadAll("\"say \"\"hi\"\"\",\"\"\"\"\n");
            Assert.Equal(["say \"hi\"", "\""], records[0]);
        }

        [Fact]
        public async Task A_quote_in_the_middle_of_an_unquoted_value_is_an_ordinary_character()
        {
            var records = await ReadAll("5\" pipe,a\"b\n");
            Assert.Equal(["5\" pipe", "a\"b"], records[0]);
        }

        [Fact]
        public async Task An_empty_quoted_value_and_empty_fields_are_empty_strings()
        {
            var records = await ReadAll("\"\",,x,\n");
            Assert.Equal(["", "", "x", ""], records[0]);
        }

        [Fact]
        public async Task Line_breaks_can_be_CRLF_LF_or_a_lone_CR()
        {
            var records = await ReadAll("a\r\nb\nc\rd");
            Assert.Equal(["a", "b", "c", "d"], records.Select(r => r[0]));
        }

        [Fact]
        public async Task A_line_break_inside_quotes_is_kept_and_counted_in_the_line_numbers()
        {
            var reader = new CsvRecordReader(new StringReader("h\n\"a\r\nb\",1\nlast\n"), ',', false);
            Assert.Equal(["h"], await reader.ReadAsync() ?? []);
            Assert.Equal(1, reader.RecordLine);

            var second = await reader.ReadAsync();
            Assert.Equal(["a\r\nb", "1"], second ?? []);
            Assert.Equal(2, reader.RecordLine);

            // The quoted value spans two lines (CRLF counts one), so the next record starts on line 4.
            Assert.Equal(["last"], await reader.ReadAsync() ?? []);
            Assert.Equal(4, reader.RecordLine);
            Assert.Null(await reader.ReadAsync());
        }

        [Fact]
        public async Task Blank_lines_are_skipped_but_counted()
        {
            var reader = new CsvRecordReader(new StringReader("a\n\n\r\nb\n\n"), ',', false);
            Assert.Equal(["a"], await reader.ReadAsync() ?? []);
            Assert.Equal(1, reader.RecordLine);
            Assert.Equal(["b"], await reader.ReadAsync() ?? []);
            Assert.Equal(4, reader.RecordLine);
            Assert.Null(await reader.ReadAsync());
        }

        [Fact]
        public async Task A_line_of_delimiters_is_a_record_of_empty_values()
        {
            var records = await ReadAll("a,b\n,\n");
            Assert.Equal(["", ""], records[1]);
        }

        [Fact]
        public async Task A_final_record_needs_no_line_break_and_a_final_line_break_adds_no_record()
        {
            Assert.Single(await ReadAll("a,b"));
            Assert.Single(await ReadAll("a,b\n"));
            Assert.Single(await ReadAll("a,b\r\n"));
            Assert.Empty(await ReadAll(""));
        }

        [Fact]
        public async Task A_record_that_a_cut_interrupts_is_dropped()
        {
            var records = await ReadAll("a,b\nc,d", ',', cut: true);
            Assert.Single(records);
        }

        [Fact]
        public async Task Text_after_a_closing_quote_is_an_error_with_the_line()
        {
            var error = await Fails("a\n\"x\"y,b\n");
            Assert.Equal("Line 2: a closing quote must be followed by the delimiter or the end of the line.", error.Message);
            Assert.Equal(2, error.Line);
        }

        [Fact]
        public async Task A_quote_that_never_ends_is_an_error_unless_the_input_is_cut()
        {
            var error = await Fails("a\nb,\"never ends\nstill\n");
            Assert.Equal("Line 2: a quoted value starts here and never ends.", error.Message);
            Assert.Equal(2, error.Line);

            var records = await ReadAll("a\nb,\"never ends\nstill\n", ',', cut: true);
            Assert.Single(records);
        }

        [Fact]
        public async Task A_NUL_character_is_an_error()
        {
            var error = await Fails("a\nb\0c\n");
            Assert.Equal("Line 2 contains a NUL character, which PostgreSQL text can't hold.", error.Message);
            Assert.Equal(2, error.Line);
        }

        [Fact]
        public async Task A_row_over_1_MiB_is_an_error_with_its_line()
        {
            var error = await Fails("a\n" + new string('x', CsvImportLimits.MaxRecordChars + 1) + "\n");
            Assert.Equal("Line 2: the row is longer than 1 MB, the most one row may hold. A quoted value that never ends causes this too.", error.Message);
            Assert.Equal(2, error.Line);
        }

        [Fact]
        public async Task A_row_of_exactly_1_MiB_is_fine()
        {
            var records = await ReadAll(new string('x', CsvImportLimits.MaxRecordChars) + "\n");
            Assert.Single(records);
        }

        [Fact]
        public async Task Invalid_UTF8_is_an_error_that_names_a_line()
        {
            // Past the reader's first 64 KB block, so that the decoder reaches the bad bytes after records were read.
            var good = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("a,b\n", 20000)));
            byte[] bytes = [.. good, 0xC3, 0x28, .. "\n"u8];

            await using var stream = new MemoryStream(bytes);
            using var text = CsvText.OpenReader(stream);
            var error = await Assert.ThrowsAsync<CsvFormatException>(() => ReadAll(text));

            Assert.True(error.Line > 1);
            Assert.Equal($"Line {error.Line} is not UTF-8 text. Save the file as UTF-8 (in Excel: CSV UTF-8) and try again.", error.Message);
        }

        [Fact]
        public async Task A_leading_byte_order_mark_is_dropped()
        {
            await using var stream = new MemoryStream([.. Encoding.UTF8.GetPreamble(), .. "a,b\n1,2\n"u8]);
            using var text = CsvText.OpenReader(stream);
            var records = await ReadAll(text);

            Assert.Equal(["a", "b"], records[0]);
        }

        [Fact]
        public async Task A_UTF16_file_is_refused_as_not_UTF8()
        {
            await using var stream = new MemoryStream([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("a,b\n1,2\n")]);
            using var text = CsvText.OpenReader(stream);
            var error = await Assert.ThrowsAsync<CsvFormatException>(() => ReadAll(text));

            Assert.Contains("is not UTF-8 text", error.Message);
        }

        [Fact]
        public async Task Multi_byte_characters_survive()
        {
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("naïve,日本語\n"));
            using var text = CsvText.OpenReader(stream);
            var records = await ReadAll(text);

            Assert.Equal(["naïve", "日本語"], records[0]);
        }
    }
}
