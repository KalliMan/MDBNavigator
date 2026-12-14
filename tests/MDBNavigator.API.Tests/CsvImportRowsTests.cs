using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.Workbench.Application.CsvImport;

namespace MDBNavigator.API.Tests
{
    public class CsvImportRowsTests
    {
        private static CsvImportOptions Options(bool hasHeader = true, bool emptyAsNull = true, params int[] sources)
            => new("s", "t", TableImportMode.Append, CsvDelimiter.Comma, hasHeader, emptyAsNull,
                sources.Select(s => new CsvImportColumnInput(s, "c" + s, null)).ToList());

        private static async Task<List<string?[]>> Read(string text, CsvImportOptions options, CsvLineMap? lines = null)
        {
            var reader = new CsvRecordReader(new StringReader(text), ',', false);
            var rows = new List<string?[]>();
            await foreach (var row in CsvImportRows.ReadAsync(reader, options, lines ?? new CsvLineMap()))
            {
                rows.Add(row);
            }
            return rows;
        }

        private static void Same(string?[] expected, string?[] actual)
            => Assert.Equal((IReadOnlyList<string?>)expected, actual);

        [Fact]
        public async Task The_header_is_skipped()
        {
            var rows = await Read("a,b\n1,2\n3,4\n", Options(true, true, 0, 1));
            Assert.Equal(2, rows.Count);
            Same(["1", "2"], rows[0]);
        }

        [Fact]
        public async Task Without_a_header_the_first_record_is_a_row()
        {
            var rows = await Read("1,2\n3,4\n", Options(false, true, 0, 1));
            Assert.Equal(2, rows.Count);
        }

        [Fact]
        public async Task The_chosen_columns_come_in_the_options_order()
        {
            var rows = await Read("a,b,c\n1,2,3\n", Options(true, true, 2, 0));
            Same(["3", "1"], rows[0]);
        }

        [Fact]
        public async Task Empty_values_become_null_when_asked_and_stay_empty_otherwise()
        {
            var asNull = await Read("a,b\n,x\n", Options(true, true, 0, 1));
            Same([null, "x"], asNull[0]);

            var asEmpty = await Read("a,b\n,x\n", Options(true, false, 0, 1));
            Same(["", "x"], asEmpty[0]);
        }

        [Fact]
        public async Task A_value_of_spaces_is_not_empty()
        {
            var rows = await Read("a\n  \n", Options(true, true, 0));
            Same(["  "], rows[0]);
        }

        [Fact]
        public async Task A_record_of_another_width_is_an_error_with_its_line()
        {
            var error = await Assert.ThrowsAsync<CsvFormatException>(() => Read("a,b,c\n1,2,3\n4,5\n", Options(true, true, 0)));
            Assert.Equal("Line 3 has 2 values; the first line has 3.", error.Message);
            Assert.Equal(3, error.Line);
        }

        [Fact]
        public async Task A_source_beyond_the_width_is_an_error_without_a_line()
        {
            var error = await Assert.ThrowsAsync<CsvFormatException>(() => Read("a,b\n1,2\n", Options(true, true, 0, 2)));
            Assert.Equal("The file has 2 columns, but column 3 was chosen.", error.Message);
            Assert.Null(error.Line);
        }

        [Fact]
        public async Task More_than_1600_columns_is_an_error()
        {
            var header = string.Join(',', Enumerable.Repeat("x", 1601));
            var error = await Assert.ThrowsAsync<CsvFormatException>(() => Read(header + "\n", Options(true, true, 0)));
            Assert.Equal("The file has 1601 columns; a table can have at most 1,600.", error.Message);
            Assert.Null(error.Line);
        }

        [Fact]
        public async Task Lines_are_recorded_for_every_row()
        {
            var lines = new CsvLineMap();
            // Header line 1, row 1 line 2, blank line 3, row 2 on lines 4-5 (a quoted line break), row 3 on line 6.
            await Read("a\n1\n\n\"x\ny\"\n3\n", Options(true, true, 0), lines);

            Assert.Equal([2L, 4L, 6L], new[] { 1L, 2L, 3L }.Select(lines.LineOf));
        }

        [Fact]
        public async Task A_header_only_file_has_no_rows()
            => Assert.Empty(await Read("a,b\n", Options(true, true, 0, 1)));

        [Fact]
        public async Task A_reader_error_passes_through()
        {
            var error = await Assert.ThrowsAsync<CsvFormatException>(() => Read("a\n\"x\"y\n", Options(true, true, 0)));
            Assert.Equal(2, error.Line);
        }
    }
}
