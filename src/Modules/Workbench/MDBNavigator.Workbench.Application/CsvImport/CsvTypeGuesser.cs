using MDBNavigator.Providers.Abstractions.TableImport;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MDBNavigator.Workbench.Application.CsvImport
{
    // Guesses a column's type from its values. The guess only has to be safe: a column that isn't clearly one type is
    // text, which takes anything. Values are not trimmed, and a number with a decimal comma is text.
    public static partial class CsvTypeGuesser
    {
        // 0 or digits without a leading zero: "007" and "01234" (ids, zip codes) must keep their zeros, so they are text.
        [GeneratedRegex(@"^[+-]?(0|[1-9][0-9]*)$", RegexOptions.CultureInvariant)]
        private static partial Regex IntegerPattern();

        // A decimal or exponent number, again without a leading zero in the integer part.
        [GeneratedRegex(@"^[+-]?((0|[1-9][0-9]*)(\.[0-9]*)?|\.[0-9]+)([eE][+-]?[0-9]+)?$", RegexOptions.CultureInvariant)]
        private static partial Regex NumericPattern();

        // yyyy-MM-dd, a space or T, HH:mm, optionally :ss and 1 to 6 fraction digits; then optionally Z, z or +HH, +HHmm,
        // +HH:mm (also -).
        [GeneratedRegex(@"^([0-9]{4}-[0-9]{2}-[0-9]{2})[ T]([0-9]{2}):([0-9]{2})(:([0-9]{2})(\.[0-9]{1,6})?)?(Z|z|[+-]([0-9]{2})(:?([0-9]{2}))?)?$",
            RegexOptions.CultureInvariant)]
        private static partial Regex TimestampPattern();

        public static ImportColumnType Guess(IEnumerable<string> values)
        {
            ImportColumnType? guess = null;
            foreach (var value in values)
            {
                if (value.Length == 0)
                {
                    continue;
                }

                var kind = KindOf(value);
                guess = guess is null ? kind : Merge(guess.Value, kind);
                if (guess == ImportColumnType.Text)
                {
                    break;
                }
            }
            return guess ?? ImportColumnType.Text;
        }

        // The narrowest type one value fits.
        private static ImportColumnType KindOf(string value)
        {
            if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase)
                || value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value.Equals("no", StringComparison.OrdinalIgnoreCase))
            {
                return ImportColumnType.Boolean;
            }

            if (IntegerPattern().IsMatch(value))
            {
                if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                {
                    return ImportColumnType.Numeric;
                }
                return number is >= int.MinValue and <= int.MaxValue ? ImportColumnType.Integer : ImportColumnType.BigInt;
            }

            if (NumericPattern().IsMatch(value))
            {
                return ImportColumnType.Numeric;
            }

            if (value.Length == 10 && IsDate(value))
            {
                return ImportColumnType.Date;
            }

            if (TimestampKind(value) is { } timestamp)
            {
                return timestamp;
            }

            return Guid.TryParseExact(value, "D", out _) ? ImportColumnType.Uuid : ImportColumnType.Text;
        }

        private static bool IsDate(string value)
            => DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        private static ImportColumnType? TimestampKind(string value)
        {
            var match = TimestampPattern().Match(value);
            if (!match.Success || !IsDate(match.Groups[1].Value))
            {
                return null;
            }

            if (int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) > 23
                || int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) > 59
                || (match.Groups[5].Success && int.Parse(match.Groups[5].Value, CultureInfo.InvariantCulture) > 59))
            {
                return null;
            }

            if (!match.Groups[7].Success)
            {
                return ImportColumnType.Timestamp;
            }

            // PostgreSQL refuses an offset beyond 15:59.
            if (match.Groups[8].Success
                && (int.Parse(match.Groups[8].Value, CultureInfo.InvariantCulture) > 15
                    || (match.Groups[10].Success && int.Parse(match.Groups[10].Value, CultureInfo.InvariantCulture) > 59)))
            {
                return null;
            }
            return ImportColumnType.TimestampTz;
        }

        // Two kinds widen within a family: integer, bigint, numeric; and date, timestamp. Any other mix is text, so
        // timestamptz stays only when every value has a zone.
        private static ImportColumnType Merge(ImportColumnType a, ImportColumnType b)
        {
            if (a == b)
            {
                return a;
            }
            if (IsNumber(a) && IsNumber(b))
            {
                return (ImportColumnType)Math.Max((int)a, (int)b);
            }
            if ((a is ImportColumnType.Date or ImportColumnType.Timestamp) && (b is ImportColumnType.Date or ImportColumnType.Timestamp))
            {
                return ImportColumnType.Timestamp;
            }
            return ImportColumnType.Text;
        }

        // Integer < BigInt < Numeric in the enum's order.
        private static bool IsNumber(ImportColumnType type) => type is ImportColumnType.Integer or ImportColumnType.BigInt or ImportColumnType.Numeric;
    }
}
