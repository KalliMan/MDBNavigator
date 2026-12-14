using MDBNavigator.Providers.Abstractions.TableImport;
using MDBNavigator.Workbench.Application.CsvImport;

namespace MDBNavigator.API.Tests
{
    public class CsvTypeGuesserTests
    {
        private static ImportColumnType Guess(params string[] values) => CsvTypeGuesser.Guess(values);

        [Theory]
        [InlineData(ImportColumnType.Boolean, "true", "False", "YES", "no")]
        [InlineData(ImportColumnType.Integer, "0", "-5", "+7", "2147483647", "-2147483648")]
        [InlineData(ImportColumnType.BigInt, "2147483648", "-2147483649", "9223372036854775807")]
        [InlineData(ImportColumnType.Numeric, "9223372036854775808", "1.5", ".5", "5.", "1e5", "-2.5E-3", "0.25")]
        [InlineData(ImportColumnType.Date, "2024-01-31", "1999-12-01")]
        [InlineData(ImportColumnType.Timestamp, "2024-01-31 10:30", "2024-01-31T10:30:15", "2024-01-31 10:30:15.123456")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-31 10:30:15Z", "2024-01-31T10:30:15z", "2024-01-31 10:30+02", "2024-01-31 10:30:00+0530", "2024-01-31 10:30:00.5-05:00")]
        [InlineData(ImportColumnType.Uuid, "123e4567-e89b-12d3-a456-426614174000")]
        [InlineData(ImportColumnType.Text, "hello", "x1", "1,5", " 1", "1 ")]
        public void Each_kind_of_value_gets_its_type(ImportColumnType expected, params string[] values)
        {
            foreach (var value in values)
            {
                Assert.Equal(expected, Guess(value));
            }
            Assert.Equal(expected, Guess(values));
        }

        [Theory]
        [InlineData("007")]
        [InlineData("01234")]
        [InlineData("-01")]
        [InlineData("00.5")]
        [InlineData("01e5")]
        public void Leading_zeros_mean_text(string value)
            => Assert.Equal(ImportColumnType.Text, Guess(value));

        [Theory]
        [InlineData("2024-02-30")]
        [InlineData("2024-13-01")]
        [InlineData("2024-1-5")]
        [InlineData("2024-01-31 24:00")]
        [InlineData("2024-01-31 10:60")]
        [InlineData("2024-01-31 10:30:15.1234567")]
        [InlineData("2024-01-31 10:30+16")]
        [InlineData("123e4567e89b12d3a456426614174000")]
        public void A_value_that_only_looks_like_a_date_or_uuid_is_text(string value)
            => Assert.Equal(ImportColumnType.Text, Guess(value));

        [Fact]
        public void Integers_widen_to_bigint_and_numeric()
        {
            Assert.Equal(ImportColumnType.BigInt, Guess("1", "3000000000"));
            Assert.Equal(ImportColumnType.Numeric, Guess("1", "3000000000", "1.5"));
            Assert.Equal(ImportColumnType.Numeric, Guess("1.5", "2"));
            Assert.Equal(ImportColumnType.Numeric, Guess("99999999999999999999", "1"));
        }

        [Fact]
        public void Dates_widen_to_timestamp()
            => Assert.Equal(ImportColumnType.Timestamp, Guess("2024-01-31", "2024-02-01 10:00"));

        [Fact]
        public void Other_mixes_are_text()
        {
            Assert.Equal(ImportColumnType.Text, Guess("1", "true"));
            Assert.Equal(ImportColumnType.Text, Guess("1", "abc"));
            Assert.Equal(ImportColumnType.Text, Guess("2024-01-31", "5"));
            // timestamptz only when every value has a zone.
            Assert.Equal(ImportColumnType.Text, Guess("2024-01-31 10:00Z", "2024-01-31 10:00"));
            Assert.Equal(ImportColumnType.Text, Guess("2024-01-31 10:00Z", "2024-01-31"));
        }

        [Fact]
        public void Empty_values_are_ignored()
        {
            Assert.Equal(ImportColumnType.Integer, Guess("1", "", "2"));
            Assert.Equal(ImportColumnType.Text, Guess("", "", ""));
            Assert.Equal(ImportColumnType.Text, Guess());
        }

        [Fact]
        public void Jsonb_is_never_guessed()
            => Assert.Equal(ImportColumnType.Text, Guess("{\"a\":1}", "[1,2]"));
    }
}
