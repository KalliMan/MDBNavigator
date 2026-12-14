using MDBNavigator.Workbench.Application.CsvImport;

namespace MDBNavigator.API.Tests
{
    public class CsvLineMapTests
    {
        [Fact]
        public void With_nothing_added_a_row_is_its_own_line()
            => Assert.Equal(7, new CsvLineMap().LineOf(7));

        [Fact]
        public void A_header_shifts_every_row_by_one()
        {
            var map = new CsvLineMap();
            for (var row = 1; row <= 1000; row++)
            {
                map.Add(row, row + 1);
            }
            Assert.Equal(2, map.LineOf(1));
            Assert.Equal(501, map.LineOf(500));
            Assert.Equal(1001, map.LineOf(1000));
        }

        [Fact]
        public void Blank_lines_and_multi_line_values_shift_the_rows_after_them()
        {
            // Header on line 1; row 1 on 2; row 2 on 3; blank line 4; row 3 on 5; row 4 spans lines 6-7; row 5 on 8.
            var map = new CsvLineMap();
            map.Add(1, 2);
            map.Add(2, 3);
            map.Add(3, 5);
            map.Add(4, 6);
            map.Add(5, 8);

            Assert.Equal([2L, 3L, 5L, 6L, 8L], new[] { 1L, 2L, 3L, 4L, 5L }.Select(map.LineOf));
        }

        [Fact]
        public void Rows_after_the_last_change_use_the_last_known_offset()
        {
            var map = new CsvLineMap();
            map.Add(1, 2);
            map.Add(2, 4);

            Assert.Equal(104, map.LineOf(102));
        }

        [Fact]
        public void A_row_between_two_changes_uses_the_earlier_offset()
        {
            var map = new CsvLineMap();
            map.Add(1, 2);
            map.Add(10, 12);

            Assert.Equal(6, map.LineOf(5));
            Assert.Equal(12, map.LineOf(10));
        }
    }
}
