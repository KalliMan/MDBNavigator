using MDBNavigator.Providers.Abstractions.TableImport;
using System.Globalization;

namespace MDBNavigator.Workbench.Application.CsvImport
{
    // Whether a column that looks like numbers keeps everything its texts say when it is stored as one: a whole number of 64 bits or a double, which
    // is all SQLite has. Its import refuses a number with more digits (SqliteImportColumn) and drops a +, so the dialog offers text for such a column
    // from the start.
    public static class CsvNumberCheck
    {
        // As many digits after a + are a phone number.
        private const int PhoneDigits = 7;

        // guess: CsvTypeGuesser's for these values. Null when it isn't a number's.
        public static bool? AreSafe(ImportColumnType guess, IEnumerable<string> values) => guess switch
        {
            ImportColumnType.Integer or ImportColumnType.BigInt => values.All(value => !IsPhone(value)),
            ImportColumnType.Numeric => values.All(value => value.Length == 0 || (!IsPhone(value) && FitsDouble(value))),
            _ => null
        };

        private static bool IsPhone(string value) => value.Length > PhoneDigits && value[0] == '+' && value.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

        // The shortest text of the double has the same digits.
        private static bool FitsDouble(string value)
        {
            var number = double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
            return double.IsFinite(number) && Digits(number.ToString("R", CultureInfo.InvariantCulture)) == Digits(value);
        }

        // The significant digits and the power of ten of the last one: 1.20 and 12E-1 are both ("12", -1).
        private static (string Digits, long Exponent) Digits(string number)
        {
            var parts = number.TrimStart('+', '-').Split('e', 'E');
            // An exponent that is no long belongs to a 0 here, or to a number that is no double.
            var exponent = parts.Length > 1 && long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var given) ? given : 0;
            var point = parts[0].IndexOf('.');
            var digits = parts[0].Replace(".", "").TrimStart('0');
            var trimmed = digits.TrimEnd('0');
            return trimmed.Length == 0 ? ("0", 0) : (trimmed, exponent - (point < 0 ? 0 : parts[0].Length - point - 1) + digits.Length - trimmed.Length);
        }
    }
}
