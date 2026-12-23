using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL
{
    // A column on its way from another database type into a column of PostgreSQL, new or existing. Pure.
    // PostgreSQL's input functions change some texts without a word: they round numbers and fractions of a second, cut names and
    // the blanks at the end of a text, and take 007 or yes. So every value is checked here before it is sent, and what gets through
    // means the same there. What only the server can tell (an enum's values, a domain's checks) it refuses itself.
    internal sealed class PostgresTransferColumn
    {
        // The most digits of a second that a type of PostgreSQL keeps.
        internal const int MostFractionDigits = 6;

        // The bytes of a name (a column's name, and the type of that name).
        internal const int MaxNameBytes = 63;

        private readonly PostgresEncoding _encoding;
        private readonly SharedTypeKind _from;

        internal PostgresTransferColumn(SharedColumn source, PostgresTransferTargetColumn target, PostgresEncoding encoding)
        {
            Source = source;
            Target = target;
            _encoding = encoding;
            _from = source.Type.Kind;
        }

        internal SharedColumn Source { get; }
        internal PostgresTransferTargetColumn Target { get; }

        // The source can have seven digits of a second, and no type of PostgreSQL has more than six: the last one is cut, which the
        // review says. Cut and not rounded, because rounding can end at 24:00:00 or in the next year. Only here: a column that
        // keeps fewer than six could have been made for more, so there a longer fraction is refused, and so it is in a text.
        internal bool CutsSeventhDigit => Source.Type.FractionDigits > MostFractionDigits && Target.FractionDigits == MostFractionDigits
            && Target.Kind is PostgresTransferKind.Time or PostgresTransferKind.Timestamp or PostgresTransferKind.TimestampTz;

        // The shared text as COPY takes it (before PostgresTableImportSql.AppendCopyLine escapes it), or why the target can't have
        // the value: a clause without the value and without a full stop, for TransferValueException. Both null: NULL.
        internal (string? Text, string? Problem) ToCopy(string? value)
        {
            if (value is null)
            {
                return (null, Target.IsNotNull ? "the target's column takes no NULL" : null);
            }
            if (_from == SharedTypeKind.Text && PostgresTransferSql.WrittenAs(Target.Kind) is { } type && SharedValue.Read(type, value).Text != value)
            {
                return No($"the text isn't written exactly as a value of the target's type {Target.DataType} is");
            }
            return Target.Kind switch
            {
                PostgresTransferKind.Integer => ToInteger(value),
                PostgresTransferKind.Numeric => ToNumeric(value),
                PostgresTransferKind.Real => ToFloat(value, 32),
                PostgresTransferKind.Double => ToFloat(value, 64),
                PostgresTransferKind.Boolean => ToBoolean(value),
                PostgresTransferKind.Time or PostgresTransferKind.Timestamp or PostgresTransferKind.TimestampTz => ToTime(value),
                // PostgreSQL's own form of bytes.
                PostgresTransferKind.Binary => (@"\x" + value, null),
                PostgresTransferKind.Date or PostgresTransferKind.Uuid => (value, null),
                _ => ToText(value)
            };
        }

        private static (string? Text, string? Problem) No(string problem) => (null, problem);

        private (string? Text, string? Problem) ToInteger(string value)
        {
            if (_from == SharedTypeKind.Boolean)
            {
                // As PostgreSQL's own boolean::integer.
                return (value == "true" ? "1" : "0", null);
            }
            var (min, max) = Target.Bits switch { 16 => (short.MinValue, short.MaxValue), 32 => (int.MinValue, int.MaxValue), _ => (long.MinValue, long.MaxValue) };
            // A -0 comes out as 0.
            return PlainDigits(value) is { } digits && long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max
                ? (SharedValue.FromInteger(number), null)
                : No(string.Create(CultureInfo.InvariantCulture, $"{Target.DataType} takes a whole number from {min} to {max}"));
        }

        private (string? Text, string? Problem) ToNumeric(string value)
        {
            if (PlainDigits(value) is not { } digits)
            {
                return No($"{Target.DataType} gets no NaN and no infinite number");
            }
            if (digits == "-0")
            {
                return ("0", null);
            }
            var plain = digits.AsSpan(digits[0] == '-' ? 1 : 0);
            var point = plain.IndexOf('.');
            var whole = (point < 0 ? plain : plain[..point]).TrimStart('0');
            var fraction = point < 0 ? default : plain[(point + 1)..];
            if (Target.HasOddScale)
            {
                // numeric(5,-2) keeps hundreds, numeric(3,5) 0.00001 to 0.00999. As a whole number of its last place, a value has at
                // most Precision digits.
                var (precision, scale) = (Target.Precision!.Value, Target.Scale!.Value);
                var isKept = scale < 0 ? fraction.IsEmpty && whole.Length <= precision - scale && whole.TrimEnd('0').Length <= Math.Max(whole.Length + scale, 0)
                    : whole.IsEmpty && (fraction.IsEmpty || (fraction.Length <= scale && fraction.TrimStart('0').Length <= precision - (scale - fraction.Length)));
                return isKept ? (digits, null) : No($"{Target.DataType} can't hold the number exactly");
            }
            var after = Target.Scale ?? PostgresTransferSql.MostPlaces;
            var before = Target.Precision - after ?? PostgresTransferSql.MostWholeDigits;
            return fraction.Length > after ? No(string.Create(CultureInfo.InvariantCulture, $"{Target.DataType} keeps {after} decimal places, and the value has more"))
                : whole.Length > before ? No(string.Create(CultureInfo.InvariantCulture, $"{Target.DataType} has room for {before} digits before the point, and the value has more"))
                : (digits, null);
        }

        // A number goes in when the column shows the same one: 0.1 does, although no floating-point number is a tenth.
        private (string? Text, string? Problem) ToFloat(string value, int bits)
        {
            if (_from == SharedTypeKind.Float32 || (_from == SharedTypeKind.Float64 && bits == 64) || value is "NaN" or "Infinity" or "-Infinity")
            {
                return (value, null);
            }
            var stored = bits == 32 ? SharedValue.FromSingle(float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture))
                : SharedValue.FromDouble(double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture));
            return PlainDigits(stored) is { } digits && digits == PlainDigits(value) ? (value, null)
                : No($"{Target.DataType} keeps about {(bits == 32 ? 7 : 15)} digits and would change the value");
        }

        private (string? Text, string? Problem) ToBoolean(string value)
            => value switch { "true" or "1" => ("true", null), "false" or "0" => ("false", null), _ => No("boolean takes true or false, 1 or 0") };

        private (string? Text, string? Problem) ToTime(string value)
        {
            if (Target.Kind == PostgresTransferKind.Timestamp && _from == SharedTypeKind.Instant)
            {
                value = InUtc(value);
            }
            var point = value.IndexOf('.');
            if (point < 0)
            {
                // Also a date, which gets the time 00:00:00.
                return (value, null);
            }
            var end = point + 1;
            while (end < value.Length && char.IsAsciiDigit(value[end]))
            {
                end++;
            }
            if (end - point - 1 <= Target.FractionDigits)
            {
                return (value, null);
            }
            return CutsSeventhDigit ? (value.Remove(end - 1, 1), null)
                : No($"{Target.DataType} keeps {(Target.FractionDigits == 0 ? "no" : Target.FractionDigits)} digits of a second's fraction, and the value has more");
        }

        // The moment as a time in UTC, for a column that keeps no offset; the review has said so. In the app, so that no
        // setting of the session has a say: PostgreSQL drops an offset there without a word. Exact, and always in the years 0001 to
        // 9999 (SqlServerTransferColumn.InUtc).
        private static string InUtc(string value)
            => SharedValue.FromDateTime(DateTimeOffset.ParseExact(value, "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture).UtcDateTime);

        // Into every type that a text can go into, and the text columns themselves.
        private (string? Text, string? Problem) ToText(string value)
        {
            if (value.Contains((char)0))
            {
                return No("it has the character U+0000, which PostgreSQL can't store");
            }
            if (_encoding.Converts && value.Any(_encoding.Changes))
            {
                return No($"it has a character that the database's encoding lacks ({_encoding.Name})");
            }
            if (Target.Kind != PostgresTransferKind.Text)
            {
                return (value, null);
            }
            if (Target.IsName)
            {
                return CountBytes(value) <= MaxNameBytes ? (value, null) : No($"it has {CountBytes(value)} bytes, more than {Target.DataType} has room for");
            }
            // A character has at least one unit in the string.
            if (Target.MaxCharacters is not { } room || (_encoding.IsNone ? CountBytes(value) : value.Length) <= room)
            {
                return (value, null);
            }
            var count = _encoding.IsNone ? CountBytes(value) : CountCharacters(value);
            return count <= room ? (value, null)
                : No(string.Create(CultureInfo.InvariantCulture, $"it has {count} {(_encoding.IsNone ? "bytes" : "characters")}, more than {Target.DataType} has room for"));
        }

        private static int CountBytes(string value) => Encoding.UTF8.GetByteCount(value);

        // As PostgreSQL counts them: an emoji is one.
        private static int CountCharacters(string value) => value.Length - value.Count(char.IsLowSurrogate);

        // A number in the shared form without an exponent: 1E+17 is 100000000000000000. Null for NaN and the infinities.
        internal static string? PlainDigits(string number)
        {
            var e = number.IndexOf('E');
            if (e < 0)
            {
                return number is "NaN" or "Infinity" or "-Infinity" ? null : number;
            }
            var sign = number[0] == '-' ? "-" : "";
            var mantissa = number[sign.Length..e];
            var digits = mantissa.Replace(".", "");
            // The place of the point in the digits.
            var place = (mantissa.IndexOf('.') is >= 0 and var point ? point : mantissa.Length) + int.Parse(number.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            return place <= 0 ? $"{sign}0.{new string('0', -place)}{digits}"
                : place >= digits.Length ? sign + digits.PadRight(place, '0')
                : $"{sign}{digits[..place]}.{digits[place..]}";
        }
    }
}
