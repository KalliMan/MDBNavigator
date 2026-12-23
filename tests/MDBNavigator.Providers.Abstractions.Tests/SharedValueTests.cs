using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;

namespace MDBNavigator.Providers.Abstractions.Tests
{
    // Every value form: what is taken (and as which text), and what is refused with which problem.
    public class SharedValueTests
    {
        private static void Good(SharedType type, string text, string expected)
        {
            Assert.Equal((expected, null), SharedValue.Read(type, text));
            Assert.Equal((expected, null), SharedValue.Read(type, expected));
        }

        private static void Bad(SharedType type, string text, string problem)
            => Assert.Equal((null, problem), SharedValue.Read(type, text));

        [Theory]
        [InlineData("true", "true")]
        [InlineData("false", "false")]
        public void Boolean_takes(string text, string expected) => Good(SharedType.Boolean, text, expected);

        [Theory]
        [InlineData("True", "it isn't true or false")]
        [InlineData("t", "it isn't true or false")]
        [InlineData("1", "it isn't true or false")]
        [InlineData("", "it isn't true or false")]
        public void Boolean_refuses(string text, string problem) => Bad(SharedType.Boolean, text, problem);

        [Theory]
        [InlineData("0", "0")]
        [InlineData("-32768", "-32768")]
        [InlineData("32767", "32767")]
        [InlineData("007", "7")]
        [InlineData("-0", "0")]
        public void Int16_takes(string text, string expected) => Good(SharedType.Int16, text, expected);

        [Theory]
        [InlineData("32768", "it is beyond the whole numbers of 16 bits")]
        [InlineData("-32769", "it is beyond the whole numbers of 16 bits")]
        [InlineData("+5", "it isn't a whole number")]
        [InlineData("1.0", "it isn't a whole number")]
        [InlineData("1e3", "it isn't a whole number")]
        [InlineData(" 5", "it isn't a whole number")]
        [InlineData("5 ", "it isn't a whole number")]
        [InlineData("-", "it isn't a whole number")]
        [InlineData("", "it isn't a whole number")]
        public void Int16_refuses(string text, string problem) => Bad(SharedType.Int16, text, problem);

        [Theory]
        [InlineData("-2147483648", "-2147483648")]
        [InlineData("2147483647", "2147483647")]
        public void Int32_takes(string text, string expected) => Good(SharedType.Int32, text, expected);

        [Theory]
        [InlineData("2147483648", "it is beyond the whole numbers of 32 bits")]
        [InlineData("-2147483649", "it is beyond the whole numbers of 32 bits")]
        public void Int32_refuses(string text, string problem) => Bad(SharedType.Int32, text, problem);

        [Theory]
        [InlineData("-9223372036854775808", "-9223372036854775808")]
        [InlineData("9223372036854775807", "9223372036854775807")]
        public void Int64_takes(string text, string expected) => Good(SharedType.Int64, text, expected);

        [Theory]
        [InlineData("9223372036854775808", "it is beyond the whole numbers of 64 bits")]
        [InlineData("1111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111", "it is beyond the whole numbers of 64 bits")]
        public void Int64_refuses(string text, string problem) => Bad(SharedType.Int64, text, problem);

        [Theory]
        [InlineData("0", "0")]
        [InlineData("-1.5", "-1.5")]
        [InlineData("1.50", "1.5")]
        [InlineData("100", "100")]
        [InlineData("100.00", "100")]
        [InlineData("007.10", "7.1")]
        [InlineData("-0.00", "0")]
        [InlineData("0.0000001", "0.0000001")]
        [InlineData("11111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111.22222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222", "11111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111.22222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222222")]
        public void Decimal_takes(string text, string expected) => Good(SharedType.Decimal(), text, expected);

        [Theory]
        [InlineData("NaN", "it isn't a number in plain digits")]
        [InlineData("Infinity", "it isn't a number in plain digits")]
        [InlineData("1e5", "it isn't a number in plain digits")]
        [InlineData(".5", "it isn't a number in plain digits")]
        [InlineData("5.", "it isn't a number in plain digits")]
        [InlineData("+1", "it isn't a number in plain digits")]
        [InlineData("1,5", "it isn't a number in plain digits")]
        [InlineData("1 000", "it isn't a number in plain digits")]
        [InlineData("--1", "it isn't a number in plain digits")]
        [InlineData("", "it isn't a number in plain digits")]
        public void Decimal_refuses(string text, string problem) => Bad(SharedType.Decimal(), text, problem);

        [Theory]
        [InlineData("999.99", "999.99")]
        [InlineData("-999.99", "-999.99")]
        [InlineData("000999.9900", "999.99")]
        public void Decimal_5_2_takes(string text, string expected) => Good(SharedType.Decimal(5, 2), text, expected);

        [Theory]
        [InlineData("1000", "it has more than 3 digits before the point")]
        [InlineData("1.005", "it has more than 2 digits after the point")]
        public void Decimal_5_2_refuses(string text, string problem) => Bad(SharedType.Decimal(5, 2), text, problem);

        [Theory]
        [InlineData("0.999", "0.999")]
        public void Decimal_3_3_takes(string text, string expected) => Good(SharedType.Decimal(3, 3), text, expected);

        [Theory]
        [InlineData("1", "it has more than 0 digits before the point")]
        public void Decimal_3_3_refuses(string text, string problem) => Bad(SharedType.Decimal(3, 3), text, problem);

        [Theory]
        [InlineData("18446744073709551615", "18446744073709551615")]
        public void Decimal_20_0_takes(string text, string expected) => Good(SharedType.Decimal(20, 0), text, expected);

        [Theory]
        [InlineData("0.5", "it has more than 0 digits after the point")]
        public void Decimal_20_0_refuses(string text, string problem) => Bad(SharedType.Decimal(20, 0), text, problem);

        [Theory]
        [InlineData("0", "0")]
        [InlineData("-0", "-0")]
        [InlineData("0.1", "0.1")]
        [InlineData("-1.5", "-1.5")]
        [InlineData("100000000000000", "100000000000000")]
        [InlineData("1E+20", "1E+20")]
        [InlineData("100000000000000000000", "1E+20")]
        [InlineData("1e-5", "1E-05")]
        [InlineData("1.7976931348623157E+308", "1.7976931348623157E+308")]
        [InlineData("5E-324", "5E-324")]
        [InlineData("0.10", "0.1")]
        [InlineData("0e999", "0")]
        [InlineData("NaN", "NaN")]
        [InlineData("Infinity", "Infinity")]
        [InlineData("-Infinity", "-Infinity")]
        public void Float64_takes(string text, string expected) => Good(SharedType.Float64, text, expected);

        [Theory]
        [InlineData("1e400", "it is beyond the floating-point numbers of 64 bits")]
        [InlineData("-1e400", "it is beyond the floating-point numbers of 64 bits")]
        [InlineData("1e-400", "it is beyond the floating-point numbers of 64 bits")]
        [InlineData("nan", "it isn't a number")]
        [InlineData("inf", "it isn't a number")]
        [InlineData("+1", "it isn't a number")]
        [InlineData(".5", "it isn't a number")]
        [InlineData("1,5", "it isn't a number")]
        [InlineData(" 1", "it isn't a number")]
        [InlineData("", "it isn't a number")]
        public void Float64_refuses(string text, string problem) => Bad(SharedType.Float64, text, problem);

        [Theory]
        [InlineData("0.1", "0.1")]
        [InlineData("16777216", "16777216")]
        [InlineData("3.4028235E+38", "3.4028235E+38")]
        [InlineData("1E-45", "1E-45")]
        [InlineData("0.1000000015", "0.1")]
        [InlineData("-0", "-0")]
        [InlineData("NaN", "NaN")]
        public void Float32_takes(string text, string expected) => Good(SharedType.Float32, text, expected);

        [Theory]
        [InlineData("1e39", "it is beyond the floating-point numbers of 32 bits")]
        [InlineData("1e-50", "it is beyond the floating-point numbers of 32 bits")]
        public void Float32_refuses(string text, string problem) => Bad(SharedType.Float32, text, problem);

        [Theory]
        [InlineData("", "")]
        [InlineData("  both ends  ", "  both ends  ")]
        [InlineData("a'b\\c", "a'b\\c")]
        [InlineData("one\ntwo", "one\ntwo")]
        [InlineData("😀", "😀")]
        public void Text_takes(string text, string expected) => Good(SharedType.Text(), text, expected);

        [Theory]
        [InlineData("abc", "abc")]
        [InlineData("😀😀😀", "😀😀😀")]
        public void Text_3_takes(string text, string expected) => Good(SharedType.Text(3), text, expected);

        [Theory]
        [InlineData("abcd", "it has more than 3 characters")]
        [InlineData("😀😀😀😀", "it has more than 3 characters")]
        public void Text_3_refuses(string text, string problem) => Bad(SharedType.Text(3), text, problem);

        // A limit of 1 is written in the singular.
        [Fact]
        public void A_limit_of_one_is_singular()
        {
            Bad(SharedType.Text(1), "ab", "it has more than 1 character");
            Bad(SharedType.Binary(1), "0A1B", "it has more than 1 byte");
            Bad(SharedType.Decimal(3, 2), "10", "it has more than 1 digit before the point");
            Bad(SharedType.Decimal(3, 1), "1.25", "it has more than 1 digit after the point");
            Bad(SharedType.Time(1), "12:00:00.12", "it has more than 1 digit of a second");
        }

        [Theory]
        [InlineData("", "")]
        public void Text_0_takes(string text, string expected) => Good(SharedType.Text(0), text, expected);

        [Theory]
        [InlineData("a", "it has more than 0 characters")]
        public void Text_0_refuses(string text, string problem) => Bad(SharedType.Text(0), text, problem);

        [Theory]
        [InlineData("", "")]
        [InlineData("00FF", "00FF")]
        [InlineData("0a1b", "0A1B")]
        public void Binary_takes(string text, string expected) => Good(SharedType.Binary(), text, expected);

        [Theory]
        [InlineData("0x0A", "it isn't written in hexadecimal digits")]
        [InlineData("0A1", "it isn't written in hexadecimal digits")]
        [InlineData("0G", "it isn't written in hexadecimal digits")]
        [InlineData("0A 1B", "it isn't written in hexadecimal digits")]
        public void Binary_refuses(string text, string problem) => Bad(SharedType.Binary(), text, problem);

        [Theory]
        [InlineData("0A1B", "0A1B")]
        public void Binary_2_takes(string text, string expected) => Good(SharedType.Binary(2), text, expected);

        [Theory]
        [InlineData("0A1B2C", "it has more than 2 bytes")]
        public void Binary_2_refuses(string text, string problem) => Bad(SharedType.Binary(2), text, problem);

        [Theory]
        [InlineData("0001-01-01", "0001-01-01")]
        [InlineData("9999-12-31", "9999-12-31")]
        [InlineData("2024-02-29", "2024-02-29")]
        public void Date_takes(string text, string expected) => Good(SharedType.Date, text, expected);

        [Theory]
        [InlineData("0000-00-00", "it isn't a date from 0001-01-01 to 9999-12-31")]
        [InlineData("0000-01-01", "it isn't a date from 0001-01-01 to 9999-12-31")]
        [InlineData("10000-01-01", "it isn't a date from 0001-01-01 to 9999-12-31")]
        [InlineData("2023-02-29", "it isn't a date from 0001-01-01 to 9999-12-31")]
        [InlineData("2026-1-5", "it isn't a date from 0001-01-01 to 9999-12-31")]
        [InlineData("infinity", "it isn't a date from 0001-01-01 to 9999-12-31")]
        [InlineData("2026-12-23 BC", "it isn't a date from 0001-01-01 to 9999-12-31")]
        [InlineData("2026-12-23 00:00:00", "it isn't a date from 0001-01-01 to 9999-12-31")]
        public void Date_refuses(string text, string problem) => Bad(SharedType.Date, text, problem);

        [Theory]
        [InlineData("00:00:00", "00:00:00")]
        [InlineData("23:59:59.9999999", "23:59:59.9999999")]
        [InlineData("13:45:07.5000000", "13:45:07.5")]
        [InlineData("13:45:07.000", "13:45:07")]
        [InlineData("13:45:07.12345670000", "13:45:07.1234567")]
        public void Time_7_takes(string text, string expected) => Good(SharedType.Time(7), text, expected);

        [Theory]
        [InlineData("24:00:00", "it isn't a time from 00:00:00 to 23:59:59.9999999")]
        [InlineData("30:00:00", "it isn't a time from 00:00:00 to 23:59:59.9999999")]
        [InlineData("-01:00:00", "it isn't a time from 00:00:00 to 23:59:59.9999999")]
        [InlineData("12:60:00", "it isn't a time from 00:00:00 to 23:59:59.9999999")]
        [InlineData("12:00:60", "it isn't a time from 00:00:00 to 23:59:59.9999999")]
        [InlineData("12:00", "it isn't a time from 00:00:00 to 23:59:59.9999999")]
        [InlineData("1:00:00", "it isn't a time from 00:00:00 to 23:59:59.9999999")]
        [InlineData("12:00:00.", "it isn't a time from 00:00:00 to 23:59:59.9999999")]
        [InlineData("12:00:00+02", "it isn't a time from 00:00:00 to 23:59:59.9999999")]
        [InlineData("12:00:00.12345678", "it has more than 7 digits of a second")]
        public void Time_7_refuses(string text, string problem) => Bad(SharedType.Time(7), text, problem);

        [Theory]
        [InlineData("12:00:00.000", "12:00:00")]
        public void Time_0_takes(string text, string expected) => Good(SharedType.Time(0), text, expected);

        [Theory]
        [InlineData("12:00:00.1", "it has more than 0 digits of a second")]
        public void Time_0_refuses(string text, string problem) => Bad(SharedType.Time(0), text, problem);

        [Theory]
        [InlineData("0001-01-01 00:00:00", "0001-01-01 00:00:00")]
        [InlineData("9999-12-31 23:59:59.999999", "9999-12-31 23:59:59.999999")]
        [InlineData("2026-12-23 13:45:07.120000", "2026-12-23 13:45:07.12")]
        public void DateTime_6_takes(string text, string expected) => Good(SharedType.DateTime(6), text, expected);

        [Theory]
        [InlineData("2026-12-23T13:45:07", "it isn't a date and time in the years 0001 to 9999")]
        [InlineData("2026-12-23", "it isn't a date and time in the years 0001 to 9999")]
        [InlineData("2026-12-23 24:00:00", "it isn't a date and time in the years 0001 to 9999")]
        [InlineData("0000-00-00 00:00:00", "it isn't a date and time in the years 0001 to 9999")]
        [InlineData("2026-02-30 00:00:00", "it isn't a date and time in the years 0001 to 9999")]
        [InlineData("infinity", "it isn't a date and time in the years 0001 to 9999")]
        [InlineData("2026-12-23 13:45:07+00:00", "it isn't a date and time in the years 0001 to 9999")]
        [InlineData("2026-12-23 13:45:07.1234567", "it has more than 6 digits of a second")]
        public void DateTime_6_refuses(string text, string problem) => Bad(SharedType.DateTime(6), text, problem);

        [Theory]
        [InlineData("2026-12-23 13:45:07.1234567+02:00", "2026-12-23 13:45:07.1234567+02:00")]
        [InlineData("2026-12-23 13:45:07+00:00", "2026-12-23 13:45:07+00:00")]
        [InlineData("2026-12-23 13:45:07-00:00", "2026-12-23 13:45:07+00:00")]
        [InlineData("2026-12-23 13:45:07.500-09:30", "2026-12-23 13:45:07.5-09:30")]
        [InlineData("2026-12-23 00:00:00+14:00", "2026-12-23 00:00:00+14:00")]
        [InlineData("2026-12-23 00:00:00-14:00", "2026-12-23 00:00:00-14:00")]
        [InlineData("0001-01-01 14:00:00+14:00", "0001-01-01 14:00:00+14:00")]
        [InlineData("9999-12-31 23:59:59.9999999+00:00", "9999-12-31 23:59:59.9999999+00:00")]
        public void Instant_7_takes(string text, string expected) => Good(SharedType.Instant(7), text, expected);

        [Theory]
        [InlineData("2026-12-23 13:45:07", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        [InlineData("2026-12-23 13:45:07Z", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        [InlineData("2026-12-23 13:45:07+02", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        [InlineData("2026-12-23 13:45:07 +02:00", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        [InlineData("2026-12-23 13:45:07+14:01", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        [InlineData("2026-12-23 13:45:07+01:60", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        [InlineData("0001-01-01 00:00:00+00:01", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        [InlineData("9999-12-31 23:59:59-00:01", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        [InlineData("infinity", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        public void Instant_7_refuses(string text, string problem) => Bad(SharedType.Instant(7), text, problem);

        [Theory]
        [InlineData("2026-12-23 13:45:07.0+02:00", "2026-12-23 13:45:07+02:00")]
        public void Instant_0_takes(string text, string expected) => Good(SharedType.Instant(0), text, expected);

        [Theory]
        [InlineData("2026-12-23 13:45:07.1+02:00", "it has more than 0 digits of a second")]
        public void Instant_0_refuses(string text, string problem) => Bad(SharedType.Instant(0), text, problem);

        [Theory]
        [InlineData("6f9619ff-8b86-d011-b42d-00c04fc964ff", "6f9619ff-8b86-d011-b42d-00c04fc964ff")]
        [InlineData("6F9619FF-8B86-D011-B42D-00C04FC964FF", "6f9619ff-8b86-d011-b42d-00c04fc964ff")]
        [InlineData("00000000-0000-0000-0000-000000000000", "00000000-0000-0000-0000-000000000000")]
        public void Uuid_takes(string text, string expected) => Good(SharedType.Uuid, text, expected);

        [Theory]
        [InlineData("6f9619ff8b86d011b42d00c04fc964ff", "it isn't a UUID")]
        [InlineData("{6f9619ff-8b86-d011-b42d-00c04fc964ff}", "it isn't a UUID")]
        [InlineData("6f9619ff-8b86-d011-b42d-00c04fc964f", "it isn't a UUID")]
        [InlineData("gf9619ff-8b86-d011-b42d-00c04fc964ff", "it isn't a UUID")]
        public void Uuid_refuses(string text, string problem) => Bad(SharedType.Uuid, text, problem);

        [Theory]
        [InlineData("null", "null")]
        [InlineData("\"a\"", "\"a\"")]
        [InlineData("1.50", "1.50")]
        [InlineData("{\"b\":1, \"a\":2, \"b\":3}", "{\"b\":1, \"a\":2, \"b\":3}")]
        [InlineData(" [1] ", " [1] ")]
        [InlineData("1111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111", "1111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111111")]
        public void Json_takes(string text, string expected) => Good(SharedType.Json, text, expected);

        [Theory]
        [InlineData("", "it isn't valid JSON")]
        [InlineData("{", "it isn't valid JSON")]
        [InlineData("{'a':1}", "it isn't valid JSON")]
        [InlineData("[1,]", "it isn't valid JSON")]
        [InlineData("1 2", "it isn't valid JSON")]
        [InlineData("NaN", "it isn't valid JSON")]
        [InlineData("/* a */ 1", "it isn't valid JSON")]
        public void Json_refuses(string text, string problem) => Bad(SharedType.Json, text, problem);

        private const string HalfACharacter = "it has half of a character (a surrogate without its pair)";

        // Not InlineData: an attribute can't carry half a surrogate pair, and a NUL upsets test reports.
        [Fact]
        public void Half_a_surrogate_pair_is_no_character()
        {
            var high = ((char)0xD800).ToString();
            var low = ((char)0xDC00).ToString();

            foreach (var text in new[] { high, low, "a" + high, low + high })
            {
                Bad(SharedType.Text(), text, HalfACharacter);
                Bad(SharedType.Json, "\"" + text + "\"", HalfACharacter);
            }
        }

        [Fact]
        public void A_NUL_is_a_character()
        {
            var text = "a" + (char)0 + "b";

            Good(SharedType.Text(), text, text);
        }

        [Fact]
        public void Json_can_be_deep()
        {
            var text = new string('[', 5000) + new string(']', 5000);

            Good(SharedType.Json, text, text);
        }

        [Fact]
        public void An_escaped_half_pair_is_JSON()
        {
            var text = "\"" + '\\' + "ud800\"";

            Good(SharedType.Json, text, text);
        }

        [Fact]
        public void A_line_break_at_the_end_is_refused()
        {
            Bad(SharedType.Int32, "5\n", "it isn't a whole number");
            Bad(SharedType.Decimal(), "5\n", "it isn't a number in plain digits");
            Bad(SharedType.Float64, "5\n", "it isn't a number");
            Bad(SharedType.Date, "2026-12-23\n", "it isn't a date from 0001-01-01 to 9999-12-31");
            Bad(SharedType.Uuid, "6f9619ff-8b86-d011-b42d-00c04fc964ff\n", "it isn't a UUID");
        }

        [Theory]
        [InlineData("de-DE")]
        [InlineData("ar-SA")]
        public void The_culture_does_not_matter(string culture)
        {
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);

                Good(SharedType.Int64, "-1234567", "-1234567");
                Good(SharedType.Decimal(), "-1234.5", "-1234.5");
                Good(SharedType.Float64, "-1234.5", "-1234.5");
                Good(SharedType.Date, "2026-12-23", "2026-12-23");
                Good(SharedType.Time(7), "13:45:07.5", "13:45:07.5");
                Good(SharedType.DateTime(7), "2026-12-23 13:45:07.5", "2026-12-23 13:45:07.5");
                Good(SharedType.Instant(7), "2026-12-23 13:45:07.5-09:30", "2026-12-23 13:45:07.5-09:30");
                Assert.Equal("-1234567", SharedValue.FromInteger(-1234567));
                Assert.Equal("-1234.5", SharedValue.FromSingle(-1234.5f));
                Assert.Equal("-1234.5", SharedValue.FromDouble(-1234.5));
                Assert.Equal("2026-12-23", SharedValue.FromDate(new DateOnly(2026, 12, 23)));
                Assert.Equal("13:45:07", SharedValue.FromTime(new TimeOnly(13, 45, 7)));
                Assert.Equal("2026-12-23 13:45:07", SharedValue.FromDateTime(new DateTime(2026, 12, 23, 13, 45, 7)));
                Assert.Equal("2026-12-23 13:45:07-09:30",
                    SharedValue.FromInstant(new DateTimeOffset(2026, 12, 23, 13, 45, 7, new TimeSpan(-9, -30, 0))));
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        // What a From method writes has to be in the shared form already.
        private static void Written(SharedType type, string expected, string result)
        {
            Assert.Equal(expected, result);
            Good(type, result, result);
        }

        [Fact]
        public void Booleans_and_whole_numbers_are_written()
        {
            Written(SharedType.Boolean, "true", SharedValue.FromBoolean(true));
            Written(SharedType.Boolean, "false", SharedValue.FromBoolean(false));
            Written(SharedType.Int64, "-9223372036854775808", SharedValue.FromInteger(long.MinValue));
            Written(SharedType.Int64, "0", SharedValue.FromInteger(0));
            Written(SharedType.Int64, "9223372036854775807", SharedValue.FromInteger(long.MaxValue));
        }

        [Fact]
        public void Floats_are_written()
        {
            Written(SharedType.Float64, "0.1", SharedValue.FromDouble(0.1));
            Written(SharedType.Float64, "-0", SharedValue.FromDouble(double.NegativeZero));
            Written(SharedType.Float64, "1.7976931348623157E+308", SharedValue.FromDouble(double.MaxValue));
            Written(SharedType.Float64, "5E-324", SharedValue.FromDouble(double.Epsilon));
            Written(SharedType.Float64, "1E+20", SharedValue.FromDouble(1e20));
            Written(SharedType.Float64, "NaN", SharedValue.FromDouble(double.NaN));
            Written(SharedType.Float64, "Infinity", SharedValue.FromDouble(double.PositiveInfinity));
            Written(SharedType.Float64, "-Infinity", SharedValue.FromDouble(double.NegativeInfinity));
            Written(SharedType.Float32, "0.1", SharedValue.FromSingle(0.1f));
            Written(SharedType.Float32, "3.4028235E+38", SharedValue.FromSingle(float.MaxValue));
            Written(SharedType.Float32, "-0", SharedValue.FromSingle(float.NegativeZero));
        }

        [Fact]
        public void Bytes_and_UUIDs_are_written()
        {
            Written(SharedType.Binary(), "", SharedValue.FromBytes([]));
            Written(SharedType.Binary(), "000AFF", SharedValue.FromBytes([0x00, 0x0A, 0xFF]));
            Written(SharedType.Uuid, "6f9619ff-8b86-d011-b42d-00c04fc964ff",
                SharedValue.FromUuid(Guid.Parse("6F9619FF-8B86-D011-B42D-00C04FC964FF")));
        }

        [Fact]
        public void Dates_and_times_are_written()
        {
            Written(SharedType.Date, "0001-01-01", SharedValue.FromDate(DateOnly.MinValue));
            Written(SharedType.Date, "9999-12-31", SharedValue.FromDate(DateOnly.MaxValue));
            Written(SharedType.Time(7), "00:00:00", SharedValue.FromTime(TimeOnly.MinValue));
            Written(SharedType.Time(7), "23:59:59.9999999", SharedValue.FromTime(TimeOnly.MaxValue));
            Written(SharedType.Time(7), "13:45:07.5", SharedValue.FromTime(new TimeOnly(13, 45, 7, 500)));
            Written(SharedType.DateTime(7), "0001-01-01 00:00:00", SharedValue.FromDateTime(DateTime.MinValue));
            Written(SharedType.DateTime(7), "9999-12-31 23:59:59.9999999", SharedValue.FromDateTime(DateTime.MaxValue));
            foreach (var kind in new[] { DateTimeKind.Unspecified, DateTimeKind.Utc, DateTimeKind.Local })
            {
                Written(SharedType.DateTime(7), "2026-12-23 13:45:07",
                    SharedValue.FromDateTime(new DateTime(2026, 12, 23, 13, 45, 7, kind)));
            }
        }

        [Fact]
        public void Instants_are_written_with_their_offset()
        {
            var time = new DateTime(2026, 12, 23, 13, 45, 7);
            Written(SharedType.Instant(7), "2026-12-23 13:45:07+00:00", SharedValue.FromInstant(new DateTimeOffset(time, TimeSpan.Zero)));
            Written(SharedType.Instant(7), "2026-12-23 13:45:07+05:30", SharedValue.FromInstant(new DateTimeOffset(time, new TimeSpan(5, 30, 0))));
            Written(SharedType.Instant(7), "2026-12-23 13:45:07.5-09:30",
                SharedValue.FromInstant(new DateTimeOffset(time.AddMilliseconds(500), new TimeSpan(-9, -30, 0))));
        }
    }
}
