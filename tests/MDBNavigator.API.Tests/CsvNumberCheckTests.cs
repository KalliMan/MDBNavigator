using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.Workbench.Application.CsvImport;

namespace MDBNavigator.API.Tests
{
    public class CsvNumberCheckTests
    {
        private static bool? Check(params string[] values) => CsvNumberCheck.AreSafe(CsvTypeGuesser.Guess(values), values);

        [Theory]
        [InlineData("1", "+7", "", "9223372036854775807")]
        [InlineData("1.5", "", "0.10", "1E5", "100000", "-2.5e-3", ".5", "5.", "+0.5")]
        [InlineData("0.30000000000000004", "1.7976931348623157e308")]
        [InlineData("0.0", "0e99999999999999999999")]
        [InlineData("1e22", "10000000000000000000000")]
        public void Numbers_that_keep_all_they_say(params string[] values) => Assert.True(Check(values));

        [Theory]
        [InlineData("+49301234567")]
        [InlineData("1.5", "+4930123")]
        [InlineData("1.5", "9007199254740993")]
        [InlineData("12345678901234567890")]
        [InlineData("0.12345678901234567890")]
        [InlineData("1e400")]
        [InlineData("1e-400")]
        [InlineData("1e99999999999999999999")]
        [InlineData("1e-99999999999999999999")]
        public void Numbers_that_would_lose_something(params string[] values) => Assert.False(Check(values));

        [Theory]
        [InlineData("a")]
        [InlineData("007")]
        [InlineData("true")]
        [InlineData("2024-01-31")]
        [InlineData("")]
        public void What_is_not_a_number_is_not_asked(string value) => Assert.Null(Check(value));
    }
}
