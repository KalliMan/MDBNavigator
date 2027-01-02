using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Oracle
{
    // Text: the value in one form, the same for one value however it was typed; null when the text can't be saved as typed, and then Problem says why, for
    // the user (it never repeats the value).
    internal readonly record struct OracleEditText(string? Text, string? Problem);

    // Which text a column takes, and how a value is written and compared in SQL. Pure, so it has unit tests.
    // The server refuses a value that doesn't fit: too many digits before the point, a text that is too long, a day that doesn't exist. What it
    // changes without an error is refused here (each one tried on Oracle Free 23 and XE 21): decimals that NUMBER(p,s), FLOAT or a fraction of a
    // second doesn't keep are rounded, and so are digits beyond the 40 or so of a NUMBER; 1E-131 becomes 0; BINARY_FLOAT rounds, and makes
    // 1E39 infinite; the ten days that the calendar left out in October 1582 become the 15th; half of a character becomes another one.
    // A NULL for a column that doesn't allow it is refused by OracleTableEdits; a character that the server's character set doesn't have, and a time
    // that comes twice in its region, by OracleTableEditor, which has to ask the server.
    internal static class OracleEditValue
    {
        private static readonly Regex Number = new(@"^[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]{1,4})?\z", RegexOptions.CultureInvariant);
        // Year, month, day; hour, minute, second; the second's fraction; what follows.
        private static readonly Regex Moment = new(@"^(-?[0-9]{4})-([0-9]{2})-([0-9]{2})(?: ([0-9]{2}:[0-9]{2}:[0-9]{2})(?:\.([0-9]{1,20}))?)?(?: ([^ ]+))?\z", RegexOptions.CultureInvariant);
        private static readonly Regex Offset = new(@"^([+-])([0-9]{1,2}):([0-9]{2})\z", RegexOptions.CultureInvariant);
        private static readonly Regex Region = new(@"^[A-Za-z][A-Za-z0-9_+/-]*\z", RegexOptions.CultureInvariant);
        private static readonly Regex DayInterval = new(@"^([+-]?)([0-9]{1,9}) ([0-9]{1,2}):([0-9]{2}):([0-9]{2})(?:\.([0-9]{1,20}))?\z", RegexOptions.CultureInvariant);
        private static readonly Regex YearInterval = new(@"^([+-]?)([0-9]{1,9})-([0-9]{1,2})\z", RegexOptions.CultureInvariant);
        private static readonly Regex Hex = new(@"^(?:[0-9A-Fa-f]{2})+\z", RegexOptions.CultureInvariant);

        private const string NumberNotKept = "a number in it has more digits than Oracle's JSON keeps (about 38), or is too large or too close to 0 for it";
        private const string HalfCharacter = "it has half of a character (a lone UTF-16 surrogate)";

        private const string DateFormat = "'SYYYY-MM-DD HH24:MI:SS'";
        private const string TimestampFormat = "'SYYYY-MM-DD HH24:MI:SS.FF9'";
        private const string ZonedFormat = "'SYYYY-MM-DD HH24:MI:SS.FF9 TZR'";

        // A NUMBER has 20 digits of base 100.
        private const int NumberPairs = 20;

        // isLoaded: a value the server gave. It is brought into the same form, and not refused for what a new one is.
        internal static OracleEditText Read(OracleEditColumn column, string text, bool isLoaded = false) => column.Kind switch
        {
            OracleEditKind.Number => ReadNumber(column, text, isLoaded),
            OracleEditKind.BinaryFloat or OracleEditKind.BinaryDouble => ReadBinary(column, text, isLoaded),
            OracleEditKind.Boolean => text.Equals("true", StringComparison.OrdinalIgnoreCase) ? new("true", null)
                : text.Equals("false", StringComparison.OrdinalIgnoreCase) ? new("false", null)
                : new(null, "a boolean is written true or false"),
            OracleEditKind.Date or OracleEditKind.Timestamp or OracleEditKind.TimestampLtz or OracleEditKind.TimestampTz => ReadMoment(column, text, isLoaded),
            OracleEditKind.DayInterval => ReadDayInterval(column, text, isLoaded),
            OracleEditKind.YearInterval => YearInterval.Match(text) is { Success: true } match
                ? new(Signed(match.Groups[1].Value, $"{Whole(match.Groups[2].Value)}-{match.Groups[3].Value.PadLeft(2, '0')}"), null)
                : new(null, "years and months are written +01-06"),
            OracleEditKind.Raw => Hex.IsMatch(text) ? new(text.ToUpperInvariant(), null) : new(null, "binary data is written as two hex digits for each byte"),
            _ when isLoaded => new(text, null),
            _ when HasHalfCharacter(text) => new(null, HalfCharacter),
            OracleEditKind.Text => ReadText(column, text),
            OracleEditKind.Json => ReadJson(text),
            _ => new(text, null)
        };

        // ---- Numbers ----

        private static OracleEditText ReadNumber(OracleEditColumn column, string text, bool isLoaded)
        {
            if (!Number.IsMatch(text))
            {
                return new(null, "a number is written in digits with a point and maybe an exponent (1.5E-7), without thousands separators");
            }
            var number = Digits(text);
            var (digits, exponent) = number;
            var count = digits.TrimStart('-').Length;
            // The place of the first digit: 0 for the ones.
            var first = exponent + count - 1;
            if (digits == "0")
            {
                return new("0", null);
            }
            if (first is > 125 or < -130)
            {
                return new(null, first > 0 ? "it is too large for NUMBER" : "it is too close to 0 for NUMBER");
            }
            if (!isLoaded)
            {
                if (column.IsFloat && count > FloatDigits(column.Precision))
                {
                    return new(null, string.Create(CultureInfo.InvariantCulture, $"{column.TypeText} keeps {FloatDigits(column.Precision)} digits, and the value has more"));
                }
                if (!column.IsFloat && column.Scale is { } scale && exponent < -scale)
                {
                    return new(null, scale > 0 ? string.Create(CultureInfo.InvariantCulture, $"{column.TypeText} keeps {scale} decimal places, and the value has more")
                        : scale == 0 ? $"{column.TypeText} keeps no decimal places, and the value has some"
                        : string.Create(CultureInfo.InvariantCulture, $"{column.TypeText} keeps only multiples of 1{new string('0', -scale)}"));
                }
                if (Pairs(number) > NumberPairs)
                {
                    return new(null, "NUMBER keeps about 38 digits, and the value has more");
                }
            }
            return new(Plain(number), null);
        }

        // Of a number that Read gave. The server says it too, but older ones don't say which column it is.
        internal static string? TooManyDigits(OracleEditColumn column, string number)
        {
            if (column.IsFloat || column.Precision is not { } precision)
            {
                return null;
            }
            var (digits, exponent) = Digits(number);
            var whole = digits.TrimStart('-').Length + exponent;
            return digits != "0" && whole > precision - (column.Scale ?? 0) ? $"it has more digits than {column.TypeText} keeps" : null;
        }

        // The decimal digits a FLOAT of so many bits keeps (tried for 1 to 126).
        internal static int FloatDigits(int? bits) => (int)Math.Ceiling((bits ?? 126) * 0.30103);

        // Shown as the shortest text that gives the same number. A typed number must be exactly that one, or the server would keep another: 0.1 is
        // fine for a BINARY_FLOAT (it is the one nearest to 0.1), 0.123456789 isn't.
        private static OracleEditText ReadBinary(OracleEditColumn column, string text, bool isLoaded)
        {
            foreach (var word in new[] { "NaN", "Infinity", "-Infinity" })
            {
                if (text.Equals(word, StringComparison.OrdinalIgnoreCase))
                {
                    return new(word, null);
                }
            }
            if (!Number.IsMatch(text))
            {
                return new(null, "a number is written in digits with a point and maybe an exponent (1.5E-7), or as NaN, Infinity or -Infinity");
            }
            var shortest = column.Kind == OracleEditKind.BinaryFloat
                ? float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) is var f && float.IsFinite(f) ? f.ToString("R", CultureInfo.InvariantCulture) : null
                : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) is var d && double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : null;
            if (shortest is null)
            {
                return new(null, $"it is too large for {column.TypeText}");
            }
            // Oracle has no -0.
            shortest = shortest == "-0" ? "0" : shortest;
            if (!isLoaded && Digits(text) != Digits(shortest))
            {
                return new(null, shortest == "0" ? $"it is too close to 0 for {column.TypeText}"
                    : column.Kind == OracleEditKind.BinaryFloat ? "BINARY_FLOAT keeps about 7 significant digits, and the value has more"
                    : "BINARY_DOUBLE keeps about 16 significant digits, and the value has more");
            }
            return new(shortest, null);
        }

        // The significant digits and the power of ten of the last one: 120 is ("12", 1), -0.05 is ("-5", -2), 0 is ("0", 0).
        internal static (string Digits, int Exponent) Digits(string text)
        {
            var negative = text.StartsWith('-');
            text = text.TrimStart('+', '-');
            var exponent = 0;
            var e = text.IndexOfAny(['e', 'E']);
            if (e >= 0)
            {
                exponent = int.Parse(text[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                text = text[..e];
            }
            var point = text.IndexOf('.');
            if (point >= 0)
            {
                exponent -= text.Length - point - 1;
                text = text.Remove(point, 1);
            }
            text = text.TrimStart('0');
            var trimmed = text.TrimEnd('0');
            exponent += text.Length - trimmed.Length;
            return trimmed.Length == 0 ? ("0", 0) : ((negative ? "-" : "") + trimmed, exponent);
        }

        // The digits of base 100, from the first that isn't 0 to the last. They begin at the point: 1.23 has two, 12.3 too, 0.123 as well.
        private static int Pairs((string Digits, int Exponent) number)
        {
            var count = number.Digits.TrimStart('-').Length;
            static int Floor(int place) => place >= 0 ? place / 2 : (place - 1) / 2;
            return Floor(number.Exponent + count - 1) - Floor(number.Exponent) + 1;
        }

        // Without an exponent, as the driver writes a NUMBER.
        private static string Plain((string Digits, int Exponent) number)
        {
            var negative = number.Digits[0] == '-';
            var digits = negative ? number.Digits[1..] : number.Digits;
            var text = number.Exponent >= 0 ? digits + new string('0', number.Exponent)
                : digits.Length > -number.Exponent ? digits.Insert(digits.Length + number.Exponent, ".")
                : "0." + new string('0', -number.Exponent - digits.Length) + digits;
            return (negative ? "-" : "") + text;
        }

        // ---- Dates, times and intervals ----

        private static OracleEditText ReadMoment(OracleEditColumn column, string text, bool isLoaded)
        {
            var isZoned = column.Kind == OracleEditKind.TimestampTz;
            var match = Moment.Match(text);
            // A zone needs the time in front of it.
            if (!match.Success || match.Groups[6].Success != isZoned || (isZoned && !match.Groups[4].Success))
            {
                return new(null, column.Kind switch
                {
                    OracleEditKind.Date => "a date is written 2026-01-22 15:19:01, or 2026-01-22 for midnight",
                    OracleEditKind.TimestampTz => "it is written 2026-01-22 15:19:01 +02:00, or with a region's name, such as Europe/Berlin, in the offset's place",
                    OracleEditKind.TimestampLtz => "it is written in UTC and without a time zone, 2026-01-22 15:19:01, with more digits of the second after a point",
                    _ => "it is written 2026-01-22 15:19:01, with more digits of the second after a point"
                });
            }
            var (year, month, day) = (match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value);
            // The server takes each of these days for the 15th. It refuses every other day that doesn't exist.
            if (year == "1582" && month == "10" && int.Parse(day, CultureInfo.InvariantCulture) is > 4 and < 15)
            {
                return new(null, "the calendar has no such day: 4 October 1582 was followed by the 15th");
            }
            // With a time zone Oracle keeps the calendar's first day, and the driver then can't read the row, since in UTC it is before the calendar; XE moves it to the
            // next day. Here, because for a region the server's own query about it fails too.
            if (isZoned && !isLoaded && year == "-4712" && month == "01" && day == "01")
            {
                return new(null, "1 January -4712, the calendar's first day, can't be saved with a time zone");
            }
            var time = match.Groups[4].Success ? match.Groups[4].Value : "00:00:00";
            if (Fraction(column, match.Groups[5].Value, isLoaded, out var fraction) is { } problem)
            {
                return new(null, problem);
            }
            var moment = $"{year}-{month}-{day} {time}{fraction}";
            if (!isZoned)
            {
                return new(moment, null);
            }
            var zone = match.Groups[6].Value;
            if (Offset.Match(zone) is { Success: true } offset)
            {
                var minutes = int.Parse(offset.Groups[2].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(offset.Groups[3].Value, CultureInfo.InvariantCulture);
                return !isLoaded && OffsetProblem($"{year}-{month}-{day} {time}", offset.Groups[1].Value == "-" ? -minutes : minutes) is { } unreadable ? new(null, unreadable)
                    : new($"{moment} {offset.Groups[1].Value}{offset.Groups[2].Value.PadLeft(2, '0')}:{offset.Groups[3].Value}", null);
            }
            if (!Region.IsMatch(zone))
            {
                return new(null, "its time zone is written +02:00, or as a region's name, such as Europe/Berlin");
            }
            return new($"{moment} {zone}", null);
        }

        // Oracle takes offsets up to 15:59 on both sides, but the driver can't read such a row again, nor a moment that is in the year 10000 in UTC, and then the
        // whole table can't be shown (tried). Of today's real offsets none is outside; some regions' old ones are. A day that doesn't exist is
        // left to the server.
        private static string? OffsetProblem(string moment, int minutes)
            => minutes is <= -13 * 60 or > 14 * 60 ? "an offset must be between -12:59 and +14:00"
                : DateTime.TryParseExact(moment, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
                    && local.Ticks - TimeSpan.FromMinutes(minutes).Ticks is var utc && (utc < DateTime.MinValue.Ticks || utc > DateTime.MaxValue.Ticks)
                        ? "in UTC it is outside the years 1 to 9999"
                : null;

        // canonical: a moment with a time zone, from Read.
        internal static bool HasRegion(string canonical) => char.IsLetter(canonical[canonical.LastIndexOf(' ') + 1]);

        // What the region means at that moment, in one row: the offset in minutes, and 1 when the time comes twice, of which the server would take the second
        // without a word. The server is asked, because its table of the regions isn't this machine's: they differ for dozens of them (tried).
        // Twice: the offset was larger a day before, and with that one it is the same time of day.
        internal const string RegionQuery = @"
SELECT EXTRACT(TIMEZONE_HOUR FROM x) * 60 + EXTRACT(TIMEZONE_MINUTE FROM x),
       CASE WHEN back > INTERVAL '0' SECOND AND CAST(x - back AS TIMESTAMP) = CAST(x AS TIMESTAMP) THEN 1 ELSE 0 END
FROM (SELECT x, (CAST(x - INTERVAL '1' DAY AS TIMESTAMP) - SYS_EXTRACT_UTC(x - INTERVAL '1' DAY)) - (CAST(x AS TIMESTAMP) - SYS_EXTRACT_UTC(x)) AS back
      FROM (SELECT TO_TIMESTAMP_TZ(:p, " + ZonedFormat + @") AS x FROM SYS.DUAL))";

        // Oracle's errors about a date or a time are the ORA-018nn. Only they say that the change with this moment will fail too; after any other one, such as a
        // time limit, a time that comes twice would be saved unchecked.
        internal static bool IsAboutTheMoment(int errorNumber) => errorNumber is >= 1800 and < 1900;

        internal static string? RegionProblem(string canonical, int minutes, bool isTwice)
            => OffsetProblem(canonical.Split('.')[0], minutes)
                ?? (isTwice ? "the clocks are put back then, so this time comes twice in its region; write the offset, such as +01:00, instead of the region's name" : null);

        private static OracleEditText ReadDayInterval(OracleEditColumn column, string text, bool isLoaded)
        {
            var match = DayInterval.Match(text);
            if (!match.Success)
            {
                return new(null, "days and a time are written +005 04:03:02, with more digits of the second after a point");
            }
            return Fraction(column, match.Groups[6].Value, isLoaded, out var fraction) is { } problem ? new(null, problem)
                : new(Signed(match.Groups[1].Value, $"{Whole(match.Groups[2].Value)} {match.Groups[3].Value.PadLeft(2, '0')}:{match.Groups[4].Value}:{match.Groups[5].Value}{fraction}"), null);
        }

        // fraction: ".785" or "", without the zeros at the end. Returns what is wrong: digits that the column doesn't keep must be zeros, or the server
        // would round them.
        private static string? Fraction(OracleEditColumn column, string digits, bool isLoaded, out string fraction)
        {
            var kept = digits.TrimEnd('0');
            fraction = kept.Length == 0 ? "" : "." + kept;
            var places = column.Kind == OracleEditKind.Date ? 0 : column.Scale ?? 0;
            return isLoaded || kept.Length <= places ? null
                : places == 0 ? $"{column.TypeText} keeps whole seconds, and the value has a fraction of a second"
                : string.Create(CultureInfo.InvariantCulture, $"{column.TypeText} keeps {places} digits of a second, and the value has more");
        }

        private static string Whole(string digits) => digits.TrimStart('0') is { Length: > 0 } whole ? whole : "0";

        private static string Signed(string sign, string text) => (sign == "-" && text.Any(c => c is >= '1' and <= '9') ? "-" : "+") + text;

        // ---- Texts ----

        // The server says it too, but not for a text of more than 32,767 bytes, where its message is about the driver.
        private static OracleEditText ReadText(OracleEditColumn column, string text)
        {
            var characters = column.IsNational ? text.Length : text.EnumerateRunes().Count();
            return column.MaxCharacters is { } room && characters > room
                    ? new(null, string.Create(CultureInfo.InvariantCulture, $"{column.TypeText} has room for {room} characters, and the value has {characters}"))
                // Never more than the server counts: one byte for each character at least.
                : column.MaxBytes is { } bytes && characters > bytes
                    ? new(null, string.Create(CultureInfo.InvariantCulture, $"{column.TypeText} has room for {bytes} bytes, and the value has more"))
                : new(text, null);
        }

        // Oracle's JSON keeps a number as a NUMBER and rounds it. One that is outside of NUMBER's range becomes a BINARY_DOUBLE on some servers, which couldn't be
        // changed from here again, and 0 or an error on others. Its reader also takes what isn't JSON by the standard ({a: 1}), which couldn't be checked here.
        private static OracleEditText ReadJson(string text)
        {
            try
            {
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { MaxDepth = 1000 });
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.Number && !KeepsNumber(Encoding.UTF8.GetString(reader.ValueSpan)))
                    {
                        return new(null, NumberNotKept);
                    }
                    // \ud800 without its other half: the server would save another character. Reading the text finds it.
                    if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName && reader.ValueIsEscaped)
                    {
                        _ = reader.GetString();
                    }
                }
                return new(text, null);
            }
            // An exponent of more than nine digits or so.
            catch (OverflowException)
            {
                return new(null, NumberNotKept);
            }
            catch (InvalidOperationException)
            {
                return new(null, HalfCharacter);
            }
            catch (JsonException)
            {
                return new(null, "it isn't JSON as the standard has it: names and texts are in double quotes, and no comma comes after the last one");
            }
        }

        private static bool KeepsNumber(string text)
        {
            var number = Digits(text);
            var first = number.Exponent + number.Digits.TrimStart('-').Length - 1;
            return number.Digits == "0" || (first is <= 125 and >= -130 && Pairs(number) <= NumberPairs);
        }

        private static bool HasHalfCharacter(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    i++;
                }
                else if (char.IsSurrogate(text[i]))
                {
                    return true;
                }
            }
            return false;
        }

        // ---- Writing and comparing ----

        // How a value stands in a statement. value: the SQL of its text, a parameter or a literal (OracleTableEdits.Values). Formats are always written
        // out, so the script means the same in every session.
        internal static string Converted(OracleEditColumn column, string value) => column.Kind switch
        {
            // A literal is a number already.
            OracleEditKind.Number => value[0] == ':' ? $"TO_NUMBER({value})" : value,
            OracleEditKind.BinaryFloat => $"TO_BINARY_FLOAT({value})",
            OracleEditKind.BinaryDouble => $"TO_BINARY_DOUBLE({value})",
            OracleEditKind.Date => $"TO_DATE({value}, {DateFormat})",
            OracleEditKind.Timestamp => $"TO_TIMESTAMP({value}, {TimestampFormat})",
            OracleEditKind.TimestampTz or OracleEditKind.TimestampLtz => $"TO_TIMESTAMP_TZ({value}, {ZonedFormat})",
            OracleEditKind.DayInterval => $"TO_DSINTERVAL({value})",
            OracleEditKind.YearInterval => $"TO_YMINTERVAL({value})",
            OracleEditKind.Raw => $"HEXTORAW({value})",
            OracleEditKind.Json => $"JSON({value})",
            _ => value
        };

        // The text that goes into Converted. canonical: from Read.
        internal static string Sent(OracleEditColumn column, string canonical)
            => column.Kind switch
            {
                OracleEditKind.Timestamp or OracleEditKind.TimestampTz => WithFraction(canonical),
                // The session's zone is UTC in the app, but perhaps not where the script is run.
                OracleEditKind.TimestampLtz => WithFraction(canonical) + " +00:00",
                _ => canonical
            };

        // Without a fraction the server takes what follows for its separator, and saves 10:00:00 -05:00 as 10:00:00 +05:00 (tried).
        private static string WithFraction(string canonical)
        {
            // After the time; the year can have a minus sign in front.
            var end = canonical.IndexOf(' ') + "00:00:00".Length + 1;
            return end < canonical.Length && canonical[end] == '.' ? canonical : canonical.Insert(end, ".0");
        }

        // The condition that the column holds exactly the value it was loaded with. add: makes the SQL of a text.
        // - Numbers, dates and intervals by their value.
        // - A moment with a time zone by its text with all its parts: 12:00 +02:00 and 10:00 +00:00 are equal to =, and so somebody's change of the
        //   zone would be lost. Servers write a region's name in capitals or not.
        // - A CLOB has no =. An empty one isn't NULL, and no text can be given to compare with it.
        // - JSON by the text the server writes for it, which is how it was loaded.
        internal static string Equal(OracleEditColumn column, string canonical, Func<string, string> add)
        {
            switch (column.Kind)
            {
                case OracleEditKind.TimestampTz:
                    var zone = canonical.LastIndexOf(' ');
                    var point = canonical.IndexOf('.');
                    var fraction = point < 0 ? "" : canonical[(point + 1)..zone];
                    var full = $"{(canonical[0] == '-' ? "" : " ")}{canonical[..(point < 0 ? zone : point)]}.{fraction.PadRight(9, '0')}{canonical[zone..].ToUpperInvariant()}";
                    return $"UPPER(TO_CHAR({column.Written}, {ZonedFormat})) = {add(full)}";
                case OracleEditKind.LargeText:
                    return canonical.Length == 0 ? $"SYS.DBMS_LOB.GETLENGTH({column.Written}) = 0" : $"SYS.DBMS_LOB.COMPARE({column.Written}, {add(canonical)}) = 0";
                case OracleEditKind.Json:
                    return $"SYS.DBMS_LOB.COMPARE({JsonText(column)}, {add(canonical)}) = 0";
                case OracleEditKind.Boolean:
                    return $"{column.Written} = {add(canonical)}";
                case OracleEditKind.Text when column.OtherCollation:
                    // The plain comparison is for the index.
                    return $"{column.Written} = {add(canonical)} AND {column.Written} COLLATE BINARY = {add(canonical)}";
                default:
                    return $"{column.Written} = {Converted(column, add(Sent(column, canonical)))}";
            }
        }

        internal static string JsonText(OracleEditColumn column) => $"JSON_SERIALIZE({column.Written} RETURNING CLOB)";

        // 1 when the JSON is all that its text says. Oracle's JSON can also hold dates, binary data and floating-point numbers, which the
        // text shows as plain texts and numbers; saved again they would be that.
        internal static string IsPlainJson(OracleEditColumn column)
            => $"CASE WHEN {column.Written} IS NULL OR SYS.DBMS_LOB.COMPARE({JsonText(column)}, JSON_SERIALIZE({column.Written} RETURNING CLOB EXTENDED)) = 0 THEN 1 ELSE 0 END";
    }
}
