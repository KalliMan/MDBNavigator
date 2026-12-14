using MDBNavigator.Workbench.Application.CsvImport;

namespace MDBNavigator.API.Tests
{
    public class CsvDelimiterDetectorTests
    {
        [Theory]
        [InlineData("a,b,c\n1,2,3\n4,5,6\n", CsvDelimiter.Comma)]
        [InlineData("a;b;c\n1;2;3\n4;5;6\n", CsvDelimiter.Semicolon)]
        [InlineData("a\tb\tc\n1\t2\t3\n4\t5\t6\n", CsvDelimiter.Tab)]
        [InlineData("a|b|c\n1|2|3\n4|5|6\n", CsvDelimiter.Pipe)]
        public async Task Each_candidate_is_found(string sample, CsvDelimiter expected)
            => Assert.Equal(expected, await CsvDelimiterDetector.DetectAsync(sample, false));

        [Fact]
        public async Task A_semicolon_file_with_commas_inside_values_is_semicolon()
        {
            // Commas give 2, 3 and 2 fields: not the same in every record, so comma does not qualify.
            var sample = "name;amount\nSmith, Ann;1,5\nLee;2\n";
            Assert.Equal(CsvDelimiter.Semicolon, await CsvDelimiterDetector.DetectAsync(sample, false));
        }

        [Fact]
        public async Task A_candidate_with_quoted_values_still_counts_fields_right()
        {
            var sample = "a,b\n\"x;y\",\"z;w\"\n";
            Assert.Equal(CsvDelimiter.Comma, await CsvDelimiterDetector.DetectAsync(sample, false));
        }

        [Fact]
        public async Task No_consistent_candidate_gives_comma()
        {
            Assert.Equal(CsvDelimiter.Comma, await CsvDelimiterDetector.DetectAsync("just one column\nanother\n", false));
            Assert.Equal(CsvDelimiter.Comma, await CsvDelimiterDetector.DetectAsync("a,b\nc,d,e\n", false));
            Assert.Equal(CsvDelimiter.Comma, await CsvDelimiterDetector.DetectAsync("", false));
        }

        [Fact]
        public async Task The_candidate_with_most_fields_wins_and_a_tie_goes_to_comma()
        {
            // Two fields either way.
            Assert.Equal(CsvDelimiter.Comma, await CsvDelimiterDetector.DetectAsync("a,b;c\n1,2;3\n", false));
            // Semicolon gives 3 fields, comma 2.
            Assert.Equal(CsvDelimiter.Semicolon, await CsvDelimiterDetector.DetectAsync("a;b,c;d\n1;2,3;4\n", false));
        }

        [Fact]
        public async Task Only_the_first_20_records_are_checked()
        {
            var sample = string.Concat(Enumerable.Repeat("a;b\n", 20)) + "oops\n";
            Assert.Equal(CsvDelimiter.Semicolon, await CsvDelimiterDetector.DetectAsync(sample, false));
        }
    }
}
