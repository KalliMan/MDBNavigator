using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // The server's texts as shared ones. What needs a reader is in OracleTransferReaderTests.
    public class OracleSourceValuesTests
    {
        [Theory]
        [InlineData(" 2026-01-22 15:19:01", 0, "2026-01-22 15:19:01")]
        [InlineData(" 2026-01-22 15:19:01.120000000", 6, "2026-01-22 15:19:01.12")]
        [InlineData(" 2026-01-22 15:19:01.000000000", 7, "2026-01-22 15:19:01")]
        // Cut, not rounded: the last moment stays in its year.
        [InlineData(" 9999-12-31 23:59:59.999999999", 7, "9999-12-31 23:59:59.9999999")]
        [InlineData(" 2026-01-22 15:19:01.000000099", 7, "2026-01-22 15:19:01")]
        public void A_time_loses_only_what_the_shared_type_lacks(string text, int digits, string shared)
            => Assert.Equal((shared, (string?)null), OracleSourceValues.Moment(SharedType.DateTime(digits), text));

        [Theory]
        [InlineData(" 2026-10-25 02:30:00.500000000+01:00", "2026-10-25 02:30:00.5+01:00")]
        [InlineData(" 2026-10-25 02:30:00.000000000-11:30", "2026-10-25 02:30:00-11:30")]
        public void A_moment_keeps_its_offset(string text, string shared) => Assert.Equal((shared, (string?)null), OracleSourceValues.Moment(SharedType.Instant(7), text));

        [Theory]
        [InlineData("-0044-03-15 00:00:00", "-0044-03-15 00:00:00", "it is before the year 1")]
        [InlineData(" 1500-02-29 00:00:00", "1500-02-29 00:00:00", "it isn't a date and time in the years 0001 to 9999")]
        public void A_time_without_a_shared_form_has_a_reason(string text, string shown, string problem)
        {
            var value = OracleSourceValues.Moment(SharedType.DateTime(0), text);

            Assert.Equal(shown, value.Text);
            Assert.StartsWith(problem, value.Problem);
        }

        [Fact]
        public void A_number_has_its_digits()
        {
            var long40 = new string('9', 40);

            Assert.Equal((long40, (string?)null), OracleSourceValues.Number(SharedType.Decimal(), long40));
            Assert.Equal(("7", (string?)null), OracleSourceValues.Number(SharedType.Int16, "7"));
            Assert.NotNull(OracleSourceValues.Number(SharedType.Decimal(38, 0), long40).Problem);
            Assert.Equal(("~", "it is infinite"), OracleSourceValues.Number(SharedType.Decimal(), "~"));
            Assert.Equal(("-~", "it is infinite"), OracleSourceValues.Number(SharedType.Decimal(38, 0), "-~"));
        }
    }
}
