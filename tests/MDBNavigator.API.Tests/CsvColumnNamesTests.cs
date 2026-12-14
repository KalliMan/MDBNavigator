using MDBNavigator.Workbench.Application.CsvImport;
using System.Text;

namespace MDBNavigator.API.Tests
{
    public class CsvColumnNamesTests
    {
        [Fact]
        public void Headers_are_lowercased_and_tidied()
            => Assert.Equal(["order_id", "unit_price", "name", "e_mail"],
                CsvColumnNames.Suggest([" Order ID ", "Unit-Price ($)", "NAME", "e.mail"]));

        [Fact]
        public void Runs_of_other_characters_become_one_underscore_and_the_ends_are_trimmed()
            => Assert.Equal(["a_b", "x"], CsvColumnNames.Suggest(["a  --  b", "__x__"]));

        [Fact]
        public void Letters_of_other_alphabets_are_kept()
            => Assert.Equal(["größe", "名前"], CsvColumnNames.Suggest(["Größe", "名前"]));

        [Fact]
        public void A_name_that_starts_with_a_digit_gets_a_prefix()
            => Assert.Equal(["column_1st", "column_2024"], CsvColumnNames.Suggest(["1st", "2024"]));

        [Fact]
        public void Empty_null_and_symbol_only_headers_are_named_by_position()
            => Assert.Equal(["column_1", "column_2", "column_3"], CsvColumnNames.Suggest([null, "", "###"]));

        [Fact]
        public void Duplicates_get_a_counter_and_never_collide_with_a_later_header()
            => Assert.Equal(["name", "name_2", "name_3", "name_2_2"], CsvColumnNames.Suggest(["Name", "name", "NAME", "name_2"]));

        [Fact]
        public void A_name_is_cut_to_63_UTF8_bytes_at_a_whole_character()
        {
            var name = CsvColumnNames.Suggest([new string('a', 70)])[0];
            Assert.Equal(63, name.Length);

            // 'é' is two bytes: 31 of them are 62 bytes, and the 32nd would make 64.
            var accented = CsvColumnNames.Suggest([new string('é', 40)])[0];
            Assert.Equal(31, accented.Length);
            Assert.True(Encoding.UTF8.GetByteCount(accented) <= 63);
        }

        [Fact]
        public void A_duplicate_of_a_long_name_still_fits_in_63_bytes()
        {
            var names = CsvColumnNames.Suggest([new string('a', 70), new string('a', 70)]);
            Assert.Equal(63, names[0].Length);
            Assert.Equal(63, names[1].Length);
            Assert.EndsWith("_2", names[1]);
        }

        [Theory]
        [InlineData("Sales Report 2024.csv", "sales_report_2024")]
        [InlineData("2024 sales.csv", "table_2024_sales")]
        [InlineData("data.tar.csv", "data_tar")]
        [InlineData("customers", "customers")]
        [InlineData("---.csv", "imported_data")]
        [InlineData("", "imported_data")]
        [InlineData(null, "imported_data")]
        public void The_table_name_comes_from_the_file_name(string? fileName, string expected)
            => Assert.Equal(expected, CsvColumnNames.SuggestTable(fileName));

        [Fact]
        public void A_long_file_name_is_cut_to_63_bytes()
            => Assert.Equal(63, CsvColumnNames.SuggestTable(new string('a', 100) + ".csv").Length);
    }
}
