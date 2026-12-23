using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // The text of a value on its way from one database type to another: one form per shared type, and one text per value, so two
    // texts can be compared. Every reading half writes these forms and every writing half may count on them. NULL is no text
    // (null). The forms: docs/specs/copy-across-types.md, "The shared types".
    public static partial class SharedValue
    {
        // The value's one text, or why the type can't say it: a clause about "it" without a full stop and without the value, for
        // TransferValueException. Exactly one of the two is null. A text is in the shared form when it comes back unchanged.
        // Besides that form only these are taken: zeros that say nothing (007, 1.50, 12:00:00.500), -0 as a whole or decimal
        // number, any digits and exponent for a float (the nearest number of its width: 0.1000000015 is 0.1), small hexadecimal
        // digits, capitals in a UUID, and the offset -00:00.
        public static (string? Text, string? Problem) Read(SharedType type, string text) => type.Kind switch
        {
            SharedTypeKind.Boolean => text is "true" or "false" ? Is(text) : No("it isn't true or false"),
            SharedTypeKind.Int16 => Integer(text, short.MinValue, short.MaxValue, 16),
            SharedTypeKind.Int32 => Integer(text, int.MinValue, int.MaxValue, 32),
            SharedTypeKind.Int64 => Integer(text, long.MinValue, long.MaxValue, 64),
            SharedTypeKind.Decimal => Decimal(text, type.Precision, type.Scale),
            SharedTypeKind.Float32 => Float<float>(text, 32),
            SharedTypeKind.Float64 => Float<double>(text, 64),
            SharedTypeKind.Text => Characters(text, type.MaxLength),
            SharedTypeKind.Binary => Bytes(text, type.MaxLength),
            SharedTypeKind.Date => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                ? Is(text) : No("it isn't a date from 0001-01-01 to 9999-12-31"),
            SharedTypeKind.Time => Time(text, type.FractionDigits!.Value),
            SharedTypeKind.DateTime => DateAndTime(text, type.FractionDigits!.Value),
            SharedTypeKind.Instant => Instant(text, type.FractionDigits!.Value),
            SharedTypeKind.Uuid => Uuid().IsMatch(text) ? Is(text.ToLowerInvariant()) : No("it isn't a UUID"),
            SharedTypeKind.Json => Json(text),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown shared type.")
        };

        // ---- From .NET values, for drivers that give those ----
        // Each with its own name: as overloads, a ulong would become a float without a word.

        public static string FromBoolean(bool value) => value ? "true" : "false";

        public static string FromInteger(long value) => value.ToString(CultureInfo.InvariantCulture);

        // The shortest text that reads back as the same number, in the same width: a float written as a double has other digits.
        public static string FromSingle(float value) => value.ToString("R", CultureInfo.InvariantCulture);

        public static string FromDouble(double value) => value.ToString("R", CultureInfo.InvariantCulture);

        public static string FromBytes(ReadOnlySpan<byte> value) => Convert.ToHexString(value);

        public static string FromDate(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // F writes no zeros at the end, and no point when nothing is left.
        public static string FromTime(TimeOnly value) => value.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);

        // Whatever its Kind says: the shared type has no time zone.
        public static string FromDateTime(DateTime value) => value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);

        public static string FromInstant(DateTimeOffset value) => value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);

        public static string FromUuid(Guid value) => value.ToString("D");

        // ---- The rules ----

        private static (string? Text, string? Problem) Is(string text) => (text, null);

        private static (string? Text, string? Problem) No(string problem) => (null, problem);

        // "1 digit", "0 digits", "2 digits": a limit of 1 is common (char(1), numeric(3,2)), and its message is read by users.
        private static string Count(int number, string unit) => number == 1 ? $"1 {unit}" : $"{number} {unit}s";

        private static (string? Text, string? Problem) Integer(string text, long min, long max, int bits)
            => !WholeNumber().IsMatch(text) ? No("it isn't a whole number")
                : !long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) || number < min || number > max
                    ? No($"it is beyond the whole numbers of {bits} bits")
                : Is(FromInteger(number));

        // Text all the way: no .NET type has as many digits as PostgreSQL's numeric.
        private static (string? Text, string? Problem) Decimal(string text, int? precision, int? scale)
        {
            var match = PlainNumber().Match(text);
            if (!match.Success)
            {
                return No("it isn't a number in plain digits");
            }
            var whole = match.Groups["whole"].Value.TrimStart('0');
            var fraction = match.Groups["fraction"].Value.TrimEnd('0');
            if (precision - scale is { } places && whole.Length > places)
            {
                return No($"it has more than {Count(places, "digit")} before the point");
            }
            if (scale is { } most && fraction.Length > most)
            {
                return No($"it has more than {Count(most, "digit")} after the point");
            }
            var sign = whole.Length + fraction.Length > 0 ? match.Groups["sign"].Value : "";
            return Is($"{sign}{(whole.Length == 0 ? "0" : whole)}{(fraction.Length == 0 ? "" : "." + fraction)}");
        }

        private static (string? Text, string? Problem) Float<T>(string text, int bits) where T : struct, IBinaryFloatingPointIeee754<T>
        {
            if (text is "NaN" or "Infinity" or "-Infinity")
            {
                return Is(text);
            }
            if (!AnyNumber().IsMatch(text))
            {
                return No("it isn't a number");
            }
            // Parse gives Infinity for a number that is too big, and 0 for one that is too close to it.
            var number = T.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            var isZero = !text.TakeWhile(c => c is not ('e' or 'E')).Any(c => c is >= '1' and <= '9');
            return T.IsInfinity(number) || (T.IsZero(number) && !isZero) ? No($"it is beyond the floating-point numbers of {bits} bits")
                : Is(number.ToString("R", CultureInfo.InvariantCulture));
        }

        private static (string? Text, string? Problem) Characters(string text, int? maxLength)
        {
            var count = 0;
            for (var i = 0; i < text.Length; i++, count++)
            {
                if (char.IsSurrogate(text[i]))
                {
                    if (!char.IsSurrogatePair(text, i))
                    {
                        return No(HalfACharacter);
                    }
                    // Two UTF-16 units, one character.
                    i++;
                }
            }
            return count > maxLength ? No($"it has more than {Count(maxLength.GetValueOrDefault(), "character")}") : Is(text);
        }

        private const string HalfACharacter = "it has half of a character (a surrogate without its pair)";

        private static (string? Text, string? Problem) Bytes(string text, int? maxLength)
            => text.Length % 2 != 0 || !text.All(char.IsAsciiHexDigit) ? No("it isn't written in hexadecimal digits")
                : text.Length / 2 > maxLength ? No($"it has more than {Count(maxLength.GetValueOrDefault(), "byte")}")
                : Is(text.ToUpperInvariant());

        private static (string? Text, string? Problem) Time(string text, int digits)
        {
            var match = TimeOfDay().Match(text);
            var time = match.Groups["time"].Value;
            return !match.Success || !TimeOnly.TryParseExact(time, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                ? No("it isn't a time from 00:00:00 to 23:59:59.9999999")
                : WithFraction(match, digits, time, "");
        }

        private static (string? Text, string? Problem) DateAndTime(string text, int digits)
        {
            var match = Moment().Match(text);
            return !match.Success || match.Groups["offset"].Success || LocalTime(match) is null
                ? No("it isn't a date and time in the years 0001 to 9999")
                : WithFraction(match, digits, match.Groups["local"].Value, "");
        }

        private static (string? Text, string? Problem) Instant(string text, int digits)
        {
            var match = Moment().Match(text);
            if (!match.Success || !match.Groups["offset"].Success || LocalTime(match) is not { } local
                || OffsetMinutes(match) is not { } offset
                // The moment itself has to be in those years too. Its fraction can't matter: an offset is whole minutes.
                || local.Ticks - offset * TimeSpan.TicksPerMinute is < 0 or > MaxTicks)
            {
                return No("it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours");
            }
            return WithFraction(match, digits, match.Groups["local"].Value, offset == 0 ? "+00:00" : match.Groups["offset"].Value);
        }

        // DateTime.MaxValue.Ticks, which is no constant.
        private const long MaxTicks = 3155378975999999999;

        private static DateTime? LocalTime(Match match)
            => DateTime.TryParseExact(match.Groups["local"].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) ? local : null;

        private static int? OffsetMinutes(Match match)
        {
            var hours = int.Parse(match.Groups["hours"].Value, CultureInfo.InvariantCulture);
            var minutes = int.Parse(match.Groups["minutes"].Value, CultureInfo.InvariantCulture);
            var total = hours * 60 + minutes;
            return minutes > 59 || total > 14 * 60 ? null : match.Groups["sign"].Value == "-" ? -total : total;
        }

        private static (string? Text, string? Problem) WithFraction(Match match, int digits, string before, string after)
        {
            var fraction = match.Groups["fraction"].Value.TrimEnd('0');
            return fraction.Length > digits ? No($"it has more than {Count(digits, "digit")} of a second")
                : Is(fraction.Length == 0 ? before + after : $"{before}.{fraction}{after}");
        }

        // As the source wrote it, so blanks, order and double names stay. Only that it is one JSON value is checked.
        private static (string? Text, string? Problem) Json(string text)
        {
            // Not left to GetBytes, which would put another character in its place.
            if (Characters(text, null).Problem is { } problem)
            {
                return No(problem);
            }
            try
            {
                // The default would refuse more than 64 levels.
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { MaxDepth = int.MaxValue });
                while (reader.Read())
                {
                }
                return Is(text);
            }
            catch (JsonException)
            {
                return No("it isn't valid JSON");
            }
        }

        [GeneratedRegex(@"^-?[0-9]+\z", RegexOptions.CultureInvariant)]
        private static partial Regex WholeNumber();

        [GeneratedRegex(@"^(?<sign>-?)(?<whole>[0-9]+)(\.(?<fraction>[0-9]+))?\z", RegexOptions.CultureInvariant)]
        private static partial Regex PlainNumber();

        [GeneratedRegex(@"^-?[0-9]+(\.[0-9]+)?([eE][+-]?[0-9]+)?\z", RegexOptions.CultureInvariant)]
        private static partial Regex AnyNumber();

        [GeneratedRegex(@"^(?<time>[0-9]{2}:[0-9]{2}:[0-9]{2})(\.(?<fraction>[0-9]+))?\z", RegexOptions.CultureInvariant)]
        private static partial Regex TimeOfDay();

        [GeneratedRegex(@"^(?<local>[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2})(\.(?<fraction>[0-9]+))?(?<offset>(?<sign>[+-])(?<hours>[0-9]{2}):(?<minutes>[0-9]{2}))?\z",
            RegexOptions.CultureInvariant)]
        private static partial Regex Moment();

        [GeneratedRegex(@"^[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\z", RegexOptions.CultureInvariant)]
        private static partial Regex Uuid();
    }
}
