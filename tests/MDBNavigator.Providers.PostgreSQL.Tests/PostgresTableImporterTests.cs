using Npgsql;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    // Where COPY says it was when PostgreSQL refused a value. The import names the file line and the column instead, so
    // the message doesn't show a second line number (the data row) that differs from the file's.
    public class PostgresTableImporterTests
    {
        private static readonly string[] Columns = ["id", "amount", "a, column b", "a"];

        [Theory]
        [InlineData("COPY t, line 3, column amount: \"abc\"", 3, "amount")]
        [InlineData("COPY t, line 449990, column amount: null input", 449990, "amount")]
        [InlineData("COPY t, line 7, column id", 7, "id")]
        [InlineData("COPY t, line 12: \"1,2,3\"", 12, null)]
        [InlineData("COPY t, line 5", 5, null)]
        // A column name that holds ", column " is matched whole, not cut at its first part.
        [InlineData("COPY t, line 2, column a, column b: \"x\"", 2, "a, column b")]
        [InlineData("COPY t, line 2, column a: \"x\"", 2, "a")]
        // A column the import didn't write (it can't happen; the place is still the row).
        [InlineData("COPY t, line 4, column other: \"x\"", 4, null)]
        public void Copy_names_the_row_and_the_column(string where, long row, string? column)
        {
            var place = PostgresTableImporter.PlaceFrom(where, "t", Columns);

            Assert.NotNull(place);
            Assert.Equal(row, place.Row);
            Assert.Equal(column, place.Column);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("COPY other, line 3, column id: \"x\"")] // another table
        [InlineData("COPY t, line x")]
        [InlineData("COPY t, Zeile 3, Spalte id: \"x\"")] // lc_messages not English
        [InlineData("PL/pgSQL function check_row() line 4 at RAISE\nCOPY t, line 3")] // a trigger's error
        public void Anything_else_names_no_place(string? where)
        {
            Assert.Null(PostgresTableImporter.PlaceFrom(where, "t", Columns));
        }

        [Fact]
        public void The_description_can_leave_out_the_context_line()
        {
            var error = new PostgresException("invalid input syntax for type numeric: \"abc\"", "ERROR", "ERROR", "22P02",
                where: "COPY t, line 3, column amount: \"abc\"");

            Assert.Equal("22P02: invalid input syntax for type numeric: \"abc\"", PostgresErrorDescriber.Describe(error, withContext: false));
            Assert.Equal("22P02: invalid input syntax for type numeric: \"abc\"\nCONTEXT: COPY t, line 3, column amount: \"abc\"",
                new PostgresErrorDescriber().Describe(error));
        }
    }
}
