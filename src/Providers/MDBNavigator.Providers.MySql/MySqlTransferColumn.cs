using MDBNavigator.Providers.Abstractions.TableTransfer;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.MySql
{
    // A column on its way from another database type into a column of MySQL or MariaDB, new or existing. Pure, but it remembers which
    // characters the server was asked about (Question).
    // In strict mode the servers refuse most values that don't fit, and some they change without a word: they round decimals and
    // fractions of a second, take 26 for 2026 in a year, an enum's member in other letters or by its number, and cut the blanks at
    // the end of a char. So every value is checked here before it is sent, and what gets through means the same there.
    internal sealed partial class MySqlTransferColumn
    {
        // The most digits of a second that a type of MySQL and MariaDB keeps.
        internal const int MostFractionDigits = 6;

        // Half of a character is an error and never another character.
        private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

        private readonly SharedTypeKind _from;
        private readonly SharedType? _writtenAs;
        private readonly MySqlServerInfo _server;
        // What an import knows about the column too: whether a JSON is one that the server takes, and which characters its set has.
        private readonly MySqlImportColumn _import;
        private readonly (Int128 Min, Int128 Max) _range;
        private readonly int _digitsBefore;

        internal MySqlTransferColumn(SharedColumn source, MySqlCopyColumn target, MySqlServerInfo server)
        {
            Source = source;
            Target = target;
            _server = server;
            _from = source.Type.Kind;
            _writtenAs = _from == SharedTypeKind.Text ? MySqlTransferSql.WrittenAs(target) : null;
            _import = new MySqlImportColumn(target, server.IsMariaDb, server.TakesDeepJson);
            _range = target.Kind is MySqlEditKind.Integer or MySqlEditKind.Bit ? Range(target) : default;
            _digitsBefore = target.Kind == MySqlEditKind.Decimal ? DigitsBefore(target) : 0;
        }

        internal SharedColumn Source { get; }
        internal MySqlCopyColumn Target { get; }

        // The source can have seven digits of a second, and no type here has more than six: the last one is cut, which the review
        // says. Cut and not rounded, because rounding can end at 24:00:00 or in the next year. Only here: a column that keeps
        // fewer than six could have been made for more, so there a longer fraction is refused, and so it is in a text.
        internal bool CutsSeventhDigit => Source.Type.FractionDigits > MostFractionDigits && Target.Edit.Precision == MostFractionDigits
            && Target.Kind is MySqlEditKind.Time or MySqlEditKind.DateTime or MySqlEditKind.Timestamp;

        // ---- What a column takes ----

        // Of a whole number or a bit column.
        internal static (Int128 Min, Int128 Max) Range(MySqlCopyColumn column)
        {
            if (column.Kind == MySqlEditKind.Bit)
            {
                return (0, (Int128.One << Number(column.ColumnType, 0)) - 1);
            }
            var bits = column.DataType switch { "tinyint" => 8, "smallint" => 16, "mediumint" => 24, "bigint" => 64, _ => 32 };
            return IsUnsigned(column) ? (0, (Int128.One << bits) - 1) : (-(Int128.One << (bits - 1)), (Int128.One << (bits - 1)) - 1);
        }

        internal static int DigitsBefore(MySqlCopyColumn column) => Number(column.ColumnType, 0) - column.Edit.Scale;

        // zerofill makes a column unsigned, and both servers write the word then.
        internal static bool IsUnsigned(MySqlCopyColumn column)
            => column.Kind is MySqlEditKind.Integer or MySqlEditKind.Decimal or MySqlEditKind.Float or MySqlEditKind.Double
                && column.ColumnType.Contains("unsigned", StringComparison.OrdinalIgnoreCase);

        // The numbers in the brackets of decimal(10,2) or bit(8).
        private static int Number(string columnType, int index)
            => InBrackets().Matches(columnType) is var numbers && numbers.Count > index ? int.Parse(numbers[index].ValueSpan, CultureInfo.InvariantCulture)
                : throw new FormatException($"The type {columnType} has no number {index + 1}.");

        [GeneratedRegex("[0-9]+", RegexOptions.CultureInvariant)]
        private static partial Regex InBrackets();

        // The moments of a timestamp, in UTC. The first second is 0000-00-00 in it. From MariaDB 11.5 on it goes on to 2106.
        internal static (string First, string Last) TimestampRange(MySqlServerInfo server)
            => ("1970-01-01 00:00:01", server.IsMariaDb && server.Version >= new Version(11, 5) ? "2106-02-07 06:28:15" : "2038-01-19 03:14:07");

        // MariaDB keeps UUIDs in an order of its own and refuses those that it couldn't tell apart there (error 1292; tried with every
        // value of the two bytes on 11.8). No usual UUID is one, but NEWSEQUENTIALID() of SQL Server can give them.
        internal const string OtherUuids = "with 8 to f as its 13th digit and 01 to 80 as its 17th and 18th";

        private static bool IsUuidOfMariaDb(string value) => value[14] < '8' || byte.Parse(value.AsSpan(19, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) is 0 or > 0x80;

        // ---- Reading ----

        // The shared text as Write takes it, or why the target can't have the value: a clause without the value and without a full
        // stop, for TransferValueException. Both null: NULL.
        internal (string? Text, string? Problem) Read(string? value)
        {
            if (value is null)
            {
                // Not left to the server: a NULL would be the next number in an auto-increment column, and the current time in a
                // timestamp on MariaDB.
                return (null, Target.IsNullable ? null : "the target's column takes no NULL");
            }
            if (_writtenAs is not null && SharedValue.Read(_writtenAs, value).Text != value)
            {
                return No($"the text isn't written exactly as a value of the target's type {MySqlTransferSql.Named(Target)} is");
            }
            return Target.Kind switch
            {
                MySqlEditKind.Integer or MySqlEditKind.Bit or MySqlEditKind.Year => ToInteger(value),
                MySqlEditKind.Decimal => ToDecimal(value),
                MySqlEditKind.Float => ToFloat(value, 32),
                MySqlEditKind.Double => ToFloat(value, 64),
                MySqlEditKind.DateTime or MySqlEditKind.Timestamp or MySqlEditKind.Time => ToTime(value),
                MySqlEditKind.Binary => ToBytes(value),
                MySqlEditKind.Typed when Target.DataType == "uuid" && !IsUuidOfMariaDb(value) => No($"{_server.Name} takes no UUID {OtherUuids}"),
                MySqlEditKind.Date or MySqlEditKind.Typed => (value, null),
                MySqlEditKind.Enum => Target.Edit.Members.Contains(value, StringComparer.Ordinal) ? (value, null) : No("it isn't one of the column's values, written exactly as they are defined"),
                MySqlEditKind.Set => MySqlEditValue.Read(Target.Edit, value).Text == value ? (value, null) : No("it isn't one or more of the column's values, each once, in the order in which they are defined"),
                MySqlEditKind.Json => _import.JsonProblem(value) is { } wrong ? No(wrong) : (value, null),
                _ => ToText(value)
            };
        }

        private static (string? Text, string? Problem) No(string problem) => (null, problem);

        private (string? Text, string? Problem) ToInteger(string value)
        {
            if (_from == SharedTypeKind.Boolean)
            {
                // As the servers' own TRUE and FALSE.
                return (value == "true" ? "1" : "0", null);
            }
            // A -0 comes out as 0.
            var isWhole = Int128.TryParse(PlainDigits(value), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number);
            if (Target.Kind == MySqlEditKind.Year)
            {
                // From 1 to 99 the servers read another year.
                return isWhole && (number == 0 || number >= 1901 && number <= 2155) ? (number.ToString(CultureInfo.InvariantCulture), null) : No("a year is 0 or from 1901 to 2155");
            }
            return isWhole && number >= _range.Min && number <= _range.Max ? (number.ToString(CultureInfo.InvariantCulture), null)
                : No(string.Create(CultureInfo.InvariantCulture, $"{Target.ColumnType} takes a whole number from {_range.Min} to {_range.Max}"));
        }

        private (string? Text, string? Problem) ToDecimal(string value)
        {
            if (PlainDigits(value) is not { } digits)
            {
                return No($"{Target.ColumnType} has no NaN and no infinite number");
            }
            if (digits == "-0")
            {
                return ("0", null);
            }
            var plain = digits.AsSpan(digits[0] == '-' ? 1 : 0);
            var point = plain.IndexOf('.');
            var whole = (point < 0 ? plain : plain[..point]).TrimStart('0');
            var after = point < 0 ? 0 : plain.Length - point - 1;
            return after > Target.Edit.Scale ? No(string.Create(CultureInfo.InvariantCulture, $"{Target.ColumnType} keeps {Target.Edit.Scale} decimal places, and the value has more"))
                : whole.Length > _digitsBefore ? No(string.Create(CultureInfo.InvariantCulture, $"{Target.ColumnType} has room for {_digitsBefore} digits before the point, and the value has more"))
                : digits[0] == '-' && IsUnsigned(Target) ? No($"{Target.ColumnType} takes no negative number")
                : (digits, null);
        }

        // A number goes in when the column shows the same one: 0.1 does, although no floating-point number is a tenth.
        private (string? Text, string? Problem) ToFloat(string value, int bits)
        {
            if (value is "NaN" or "Infinity" or "-Infinity")
            {
                return No($"{Target.ColumnType} has no NaN and no infinite number");
            }
            var number = bits == 32 ? float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture) : double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (_from != SharedTypeKind.Float32 && (_from != SharedTypeKind.Float64 || bits == 32))
            {
                var shown = bits == 32 ? SharedValue.FromSingle((float)number) : SharedValue.FromDouble(number);
                if (!double.IsFinite(number) || MySqlEditValue.Digits(shown) != MySqlEditValue.Digits(value))
                {
                    return No($"{Target.ColumnType} keeps about {(bits == 32 ? 7 : 15)} digits and would change the value");
                }
            }
            if (Target.Edit.FixedDecimals is { } places && MySqlEditValue.Digits(value).Exponent < -places)
            {
                return No(string.Create(CultureInfo.InvariantCulture, $"{Target.ColumnType} keeps {places} decimal places, and the value has more"));
            }
            return number < 0 && IsUnsigned(Target) ? No($"{Target.ColumnType} takes no negative number")
                // A float as the double it is: its short text could become the float next to it.
                : (SharedValue.FromDouble(number), null);
        }

        private (string? Text, string? Problem) ToTime(string value)
        {
            // The moment as a time in UTC: a datetime keeps no offset, and the review has said so; for a timestamp the session is in
            // UTC. In the app: MySQL reads a text with an offset itself, MariaDB doesn't. Exact, and always in the years 0001 to 9999.
            if (_from == SharedTypeKind.Instant || Target.Kind == MySqlEditKind.Timestamp)
            {
                value = SharedValue.FromDateTime(DateTimeOffset.ParseExact(value, "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture).UtcDateTime);
            }
            if (Target.Kind == MySqlEditKind.Timestamp && TimestampRange(_server) is var (first, last)
                && (string.CompareOrdinal(value, first) < 0 || string.CompareOrdinal(value.Split('.')[0], last) > 0))
            {
                return No($"a timestamp of {_server.Name} is from {first} to {last} in UTC");
            }
            var point = value.IndexOf('.');
            // Without one also a date, which gets the time 00:00:00.
            if (point < 0 || value.Length - point - 1 <= Target.Edit.Precision)
            {
                return (value, null);
            }
            return CutsSeventhDigit ? (value[..^1], null)
                : No($"{Target.ColumnType} keeps {(Target.Edit.Precision == 0 ? "no" : Target.Edit.Precision)} digits of a second's fraction, and the value has more");
        }

        private (string? Text, string? Problem) ToBytes(string value)
        {
            var count = value.Length / 2;
            var room = Target.Edit.MaxLength;
            // binary(n) fills a shorter value with zero bytes.
            return Target.DataType == "binary" && count != room ? No(string.Create(CultureInfo.InvariantCulture, $"it has {count} bytes, and {Target.ColumnType} takes exactly {room}"))
                : count > room ? No(string.Create(CultureInfo.InvariantCulture, $"it has {count} bytes, more than {Target.ColumnType} has room for"))
                : (value, null);
        }

        private (string? Text, string? Problem) ToText(string value)
        {
            if (Target.Definition.IsJson && _import.JsonProblem(value) is { } wrong)
            {
                return No(wrong);
            }
            // With their note about blanks that they cut, the servers refuse what is too long; here the row and the column are sure.
            var isChar = Target.DataType == "char";
            if (isChar && value.EndsWith(' '))
            {
                return No("char keeps no blanks at the end of a text");
            }
            var room = Target.Edit.MaxLength;
            if (isChar || Target.DataType == "varchar")
            {
                // An emoji is one character.
                return value.Length > room && value.Length - value.Count(char.IsLowSurrogate) is var characters && characters > room
                    ? No(string.Create(CultureInfo.InvariantCulture, $"it has {characters} characters, more than {Target.ColumnType} has room for")) : (value, null);
            }
            // The bytes of another character set only the server can count.
            return MySqlTransferSql.IsUtf8(Target) && value.Length * 3L > room && Encoding.UTF8.GetByteCount(value) is var bytes && bytes > room
                ? No(string.Create(CultureInfo.InvariantCulture, $"it has {bytes} bytes, more than {Target.ColumnType} has room for")) : (value, null);
        }

        // A number in the shared form without an exponent: 1E+17 is 100000000000000000. Null for NaN and the infinities.
        private static string? PlainDigits(string number)
            => number is "NaN" or "Infinity" or "-Infinity" ? null : number.Contains('E') ? MySqlImportColumn.Plain(number) : number;

        // ---- What only the server knows ----

        // Characters of the text that the column's character set may not have, and what to ask the server for (MySqlImportColumn). text:
        // from Read. Null: nothing to ask.
        internal (string Sql, string Text)? Question(string? text) => Target.Kind == MySqlEditKind.Text ? _import.Question(text) : null;

        // The problem, or null.
        internal string? Answered(string asked, string? answer) => _import.Answered(asked, answer);

        // ---- Writing ----

        // text: from Read. A text goes as bytes of utf8mb4, so no backslash and no setting of the session touches it.
        internal void Write(MySqlRowWriter writer, string? text)
        {
            if (text is null)
            {
                writer.Null();
                return;
            }
            switch (Target.Kind)
            {
                case MySqlEditKind.Integer or MySqlEditKind.Bit or MySqlEditKind.Year or MySqlEditKind.Decimal:
                    writer.Value(text);
                    break;
                // In quotes: only so MySQL keeps the sign of -0 (MySqlRowWriter.Double).
                case MySqlEditKind.Float or MySqlEditKind.Double or MySqlEditKind.Date or MySqlEditKind.DateTime or MySqlEditKind.Timestamp or MySqlEditKind.Time:
                    writer.Text(text);
                    break;
                case MySqlEditKind.Binary:
                    writer.Bytes(Convert.FromHexString(text), null);
                    break;
                case MySqlEditKind.Enum or MySqlEditKind.Set when NumberOf(text) is { } number:
                    writer.Value(number);
                    break;
                default:
                    // A column of the same character set takes the bytes as its own, which is shorter.
                    writer.Bytes(StrictUtf8.GetBytes(text), Target.Kind == MySqlEditKind.Text && Target.Edit.CharacterSet == "utf8mb4" ? null : "utf8mb4");
                    break;
            }
        }

        // The number of an enum's member, or of a set's members together. By its text the server takes the first member that its
        // collation calls the same: for A in enum('a','A') that is a, without a word. (Such a column can't be made in strict mode, but it
        // can be there.) Null for a text with a ?: the catalog shows one for an emoji too, and then only the server knows the member.
        private string? NumberOf(string text)
        {
            if (text.Contains('?'))
            {
                return null;
            }
            var members = Target.Edit.Members.ToList();
            var number = Target.Kind == MySqlEditKind.Enum ? (ulong)members.IndexOf(text) + 1
                : text.Length == 0 ? 0 : text.Split(',').Aggregate(0UL, (sum, member) => sum | 1UL << members.IndexOf(member));
            return number.ToString(CultureInfo.InvariantCulture);
        }
    }
}
