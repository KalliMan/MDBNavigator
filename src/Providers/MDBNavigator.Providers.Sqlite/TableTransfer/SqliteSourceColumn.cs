using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Sqlite
{
    // A column of a SQLite table on its way to another database type: the shared type that its declared type means, and its values in that type's form. Pure.
    // SQLite doesn't hold a column to its type, so a value of another kind stops the copy: what it means is for the user to say. Only a STRICT table's few
    // types are a promise.
    internal sealed partial class SqliteSourceColumn
    {
        // Of a blob that is shown because it has no shared form. TransferValueException cuts what it shows too.
        private const int MaxShownBytes = 60;

        // Of a type that is looked at. A file can have one of a million characters, and the patterns below could take minutes for it.
        private const int MaxDeclaredType = 1000;

        private readonly SharedType _type;
        private readonly SqliteEditColumn _column;
        private string? _note;

        internal SqliteSourceColumn(SqliteEditColumn column, bool isStrict)
        {
            _column = column;
            var type = TypeOf(column.DeclaredType, isStrict);
            _type = type ?? SharedType.Text();
            Shared = new SharedColumn
            {
                Name = column.Name,
                Type = _type,
                SourceType = column.TypeName,
                // The row's number is never NULL, though its column doesn't say so.
                IsNullable = column.IsNullable && !column.IsRowNumber,
                KeyPosition = column.KeyPosition,
                // Also without AUTOINCREMENT: SQLite gives a new row the next number either way.
                IsNumbered = column.IsRowNumber,
                IsAsText = type is null,
                // SQLite takes nothing but whole numbers there.
                StopsIf = column.IsRowNumber ? null : StopsIf(type, isStrict),
                Remarks = type is null ? [new TransferRemark(TransferRemarkWeight.Loss, column.DeclaredType.Length == 0
                    ? "The column has no type, so a number in it becomes its text."
                    : "No other database knows this type, so a number in it becomes its text.")] : []
            };
        }

        internal SharedColumn Shared { get; }

        // What reading changed in the form of some values, not in what they mean. Null: nothing.
        internal TransferRemark? Note => _note is null ? null : new TransferRemark(TransferRemarkWeight.Fact, $"Column {_column.Name}: {_note}");

        // ---- The types ----

        // Null: the type's name says nothing that another database knows, or there is none. By whole words, where SQLite's own rule takes a part of one: INT is
        // in POINT, and NUM in ENUM.
        internal static SharedType? TypeOf(string declaredType, bool isStrict)
        {
            if (declaredType.Length > MaxDeclaredType)
            {
                return null;
            }
            // Without the brackets, which can be in the middle: "timestamp(6) with time zone".
            var name = Brackets().Replace(declaredType, " ");
            bool Is(Regex word) => word.IsMatch(name);

            if (declaredType.Length == 0 || (isStrict && name.Trim().Equals("ANY", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            var (first, second) = Limits(declaredType);
            return Is(WholeNumber()) ? SharedType.Int64
                : Is(TrueOrFalse()) ? SharedType.Boolean
                : Is(Floating()) ? SharedType.Float64
                // No server has more than 1,000 digits.
                : Is(ExactNumber()) ? first is > 0 and <= 1000 && second <= first ? SharedType.Decimal(first, second) : SharedType.Decimal()
                : Is(Characters()) ? SharedType.Text(first > 0 ? first : null)
                : Is(Bytes()) ? SharedType.Binary(first > 0 ? first : null)
                : Is(MomentWithZone()) ? SharedType.Instant(SharedType.MaxFractionDigits)
                : Is(Moment()) ? SharedType.DateTime(SharedType.MaxFractionDigits)
                : Is(Day()) ? SharedType.Date
                : Is(TimeOfDay()) ? SharedType.Time(SharedType.MaxFractionDigits)
                : Is(Identifier()) ? SharedType.Uuid
                : Is(JsonText()) ? SharedType.Json
                : null;
        }

        // The numbers in brackets: decimal(10, 2), varchar(20). 0 where there is none, or one that no type has.
        private static (int First, int Second) Limits(string declaredType)
        {
            var match = Numbers().Match(declaredType);
            return (Number("first"), Number("second"));

            int Number(string group) => int.TryParse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        }

        private string? StopsIf(SharedType? type, bool isStrict) => type?.Kind switch
        {
            null => "a value is a blob, or a text that isn't valid UTF-8",
            SharedTypeKind.Int64 => isStrict ? null : "a value isn't a whole number",
            SharedTypeKind.Float64 => isStrict ? null : "a value isn't a number",
            SharedTypeKind.Boolean => "a value isn't 0 or 1, true or false",
            SharedTypeKind.Decimal => type.Precision is null ? "a value isn't a number" : $"a value isn't a number, or has more digits than {_column.TypeName} says",
            SharedTypeKind.Text => type.MaxLength is { } length ? string.Create(CultureInfo.InvariantCulture, $"a value has more than {length} characters, is a blob, or isn't valid UTF-8")
                : isStrict ? "a value isn't valid UTF-8" : "a value is a blob, or a text that isn't valid UTF-8",
            SharedTypeKind.Binary => type.MaxLength is { } bytes ? string.Create(CultureInfo.InvariantCulture, $"a value isn't a blob, or has more than {bytes} bytes") : isStrict ? null : "a value isn't a blob",
            SharedTypeKind.Date => "a value isn't written as 2024-01-31",
            SharedTypeKind.Time => "a value isn't written as 13:45:00",
            SharedTypeKind.DateTime => "a value isn't written as 2024-01-31 13:45:00, or has a time zone",
            SharedTypeKind.Instant => "a value isn't written as 2024-01-31 13:45:00+01:00, with its time zone",
            SharedTypeKind.Uuid => "a value isn't written as a UUID",
            SharedTypeKind.Json => "a value isn't JSON as a text",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "SQLite's types don't become this one.")
        };

        // ---- The values ----

        // The shared text, or a clause that says why there is none. Both null: NULL.
        internal (string? Text, string? Problem) Read(SqliteValue? value) => value?.Kind switch
        {
            null => (null, null),
            SqliteValueKind.Integer => ReadInteger(value.Integer),
            SqliteValueKind.Real => ReadReal(value.Real),
            SqliteValueKind.Text => ReadText(value.Text),
            SqliteValueKind.InvalidText => (null, "it is a text whose bytes aren't valid UTF-8"),
            _ => _type.Kind == SharedTypeKind.Binary ? SharedValue.Read(_type, SharedValue.FromBytes(value.Bytes)) : (null, WrongKind("a blob"))
        };

        // For the message about a value that has no shared form.
        internal static string Shown(SqliteValue value)
            => value.Kind == SqliteValueKind.Text ? value.Text
                : value is { Bytes.Length: > MaxShownBytes } ? (value with { Bytes = value.Bytes[..MaxShownBytes] }).Literal + "…" : value.Literal;

        private (string?, string?) ReadInteger(long number) => _type.Kind switch
        {
            SharedTypeKind.Boolean => number is 0 or 1 ? (SharedValue.FromBoolean(number == 1), null) : (null, "it is a number other than 0 and 1"),
            SharedTypeKind.Int64 => (SharedValue.FromInteger(number), null),
            SharedTypeKind.Decimal or SharedTypeKind.Json => SharedValue.Read(_type, SharedValue.FromInteger(number)),
            SharedTypeKind.Text when Shared.IsAsText => (SharedValue.FromInteger(number), null),
            _ => (null, WrongKind("a number"))
        };

        private (string?, string?) ReadReal(double number)
        {
            if (Shared.IsAsText)
            {
                // As SQLite itself writes it, 5.0 and not 5: the column can have both.
                return (double.IsFinite(number) ? SqliteSqlLiteral.Real(number) : SharedValue.FromDouble(number), null);
            }
            return _type.Kind switch
            {
                SharedTypeKind.Float64 => (SharedValue.FromDouble(number), null),
                _ when !double.IsFinite(number) => (null, WrongKind("an infinite number")),
                SharedTypeKind.Decimal => SharedValue.Read(_type, PlainDigits(SharedValue.FromDouble(number))),
                SharedTypeKind.Json => (SharedValue.FromDouble(number), null),
                SharedTypeKind.Int64 => (null, number == Math.Floor(number) ? "it is beyond the whole numbers of 64 bits" : "it isn't a whole number"),
                _ => (null, WrongKind("a number"))
            };
        }

        private (string?, string?) ReadText(string text)
        {
            switch (_type.Kind)
            {
                case SharedTypeKind.Text:
                    // Valid UTF-8 has no half of a character, so without a limit there is nothing to look for.
                    return text.Length > _type.MaxLength ? SharedValue.Read(_type, text) : (text, null);
                case SharedTypeKind.Boolean when text.ToLowerInvariant() is "true" or "false":
                    return (text.ToLowerInvariant(), null);
                case SharedTypeKind.Uuid or SharedTypeKind.Json:
                    return SharedValue.Read(_type, text);
                case SharedTypeKind.Time:
                    return ClockTime().Match(text) is { Success: true } time ? SharedValue.Read(_type, TimeText(time)) : (null, "it isn't a time written as 13:45:00");
                case SharedTypeKind.Date or SharedTypeKind.DateTime or SharedTypeKind.Instant:
                    return ReadDate(text);
                default:
                    return (null, WrongKind("a text"));
            }
        }

        // The forms that SQLite's own date functions read and write, and programs keep: with a blank or a T, without seconds, with a Z.
        private (string?, string?) ReadDate(string text)
        {
            var match = DateAndTime().Match(text);
            if (!match.Success)
            {
                return (null, _type.Kind == SharedTypeKind.Date ? "it isn't a date written as 2024-01-31" : "it isn't a date and time written as 2024-01-31 13:45:00");
            }
            var (hasTime, zone) = (match.Groups["time"].Success, match.Groups["zone"].Value);
            var day = match.Groups["day"].Value;
            if (_type.Kind == SharedTypeKind.Date)
            {
                if (hasTime && (zone.Length > 0 || TimeText(match).Any(c => c is >= '1' and <= '9')))
                {
                    return (null, "it has a time of day or a time zone, and the column is for dates");
                }
                _note ??= hasTime ? "Some of the dates had the time 00:00:00, which is left out." : null;
                return SharedValue.Read(_type, day);
            }
            if (_type.Kind == SharedTypeKind.DateTime && zone.Length > 0)
            {
                return (null, "it has a time zone, and the column's type has none");
            }
            if (_type.Kind == SharedTypeKind.Instant && zone.Length == 0)
            {
                return (null, "it has no time zone, and the column's type has one");
            }
            _note ??= hasTime ? null : "Some of the values were dates without a time. It is 00:00:00 now.";
            return SharedValue.Read(_type, $"{day} {(hasTime ? TimeText(match) : "00:00:00")}{(zone is "Z" ? "+00:00" : zone)}");
        }

        // What follows the seconds stays with them.
        private static string TimeText(Match match) => match.Groups["time"].Value + (match.Groups["seconds"].Success ? match.Groups["seconds"].Value : ":00");

        private string WrongKind(string kind) => $"it is {kind}, in a column of the type {_column.TypeName}";

        // 1.5E-07 is 0.00000015. The number is finite and in the shared form.
        internal static string PlainDigits(string number)
        {
            var e = number.IndexOf('E');
            if (e < 0)
            {
                return number;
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

        private const RegexOptions Words = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        [GeneratedRegex(@"\([^)]*\)")]
        private static partial Regex Brackets();
        [GeneratedRegex(@"\(\s*(?<first>[0-9]+)\s*(,\s*(?<second>[0-9]+)\s*)?\)")]
        private static partial Regex Numbers();
        [GeneratedRegex(@"\b(TINY|SMALL|MEDIUM|BIG)?INT(EGER)?[0-9]*\b", Words)]
        private static partial Regex WholeNumber();
        [GeneratedRegex(@"\b(BOOL(EAN)?|BIT)\b", Words)]
        private static partial Regex TrueOrFalse();
        [GeneratedRegex(@"\b(REAL|FLOAT[0-9]*|DOUBLE)\b", Words)]
        private static partial Regex Floating();
        [GeneratedRegex(@"\b(NUM|NUMERIC|NUMBER|DEC|DECIMAL|(SMALL)?MONEY|CURRENCY)\b", Words)]
        private static partial Regex ExactNumber();
        [GeneratedRegex(@"\b(N?(VAR)?CHAR2?|CHARACTER|N?CLOB|(N|TINY|MEDIUM|LONG)?TEXT)\b", Words)]
        private static partial Regex Characters();
        [GeneratedRegex(@"\b((TINY|MEDIUM|LONG)?BLOB|(VAR)?BINARY|BYTEA|IMAGE)\b", Words)]
        private static partial Regex Bytes();
        [GeneratedRegex(@"\b(TIMESTAMPTZ|DATETIMEOFFSET|TIMESTAMP\s+WITH\s+TIME\s+ZONE)\b", Words)]
        private static partial Regex MomentWithZone();
        [GeneratedRegex(@"\b((SMALL)?DATETIME2?|TIMESTAMP)\b", Words)]
        private static partial Regex Moment();
        [GeneratedRegex(@"\bDATE\b", Words)]
        private static partial Regex Day();
        // Not "time with time zone", which has no shared type.
        [GeneratedRegex(@"^\s*TIME(\s+WITHOUT\s+TIME\s+ZONE)?\s*\z", Words)]
        private static partial Regex TimeOfDay();
        [GeneratedRegex(@"\b(UUID|GUID|UNIQUEIDENTIFIER)\b", Words)]
        private static partial Regex Identifier();
        [GeneratedRegex(@"\bJSON\b", Words)]
        private static partial Regex JsonText();

        [GeneratedRegex(@"^(?<time>[0-9]{2}:[0-9]{2})(?<seconds>:[0-9]{2}(\.[0-9]+)?)?\z", RegexOptions.CultureInvariant)]
        private static partial Regex ClockTime();
        [GeneratedRegex(@"^(?<day>[0-9]{4}-[0-9]{2}-[0-9]{2})([ T](?<time>[0-9]{2}:[0-9]{2})(?<seconds>:[0-9]{2}(\.[0-9]+)?)? ?(?<zone>Z|[+-][0-9]{2}:[0-9]{2})?)?\z", RegexOptions.CultureInvariant)]
        private static partial Regex DateAndTime();
    }
}
