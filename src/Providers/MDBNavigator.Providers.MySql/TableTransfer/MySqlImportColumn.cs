using MDBNavigator.Providers.Abstractions.TableImport;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.MySql
{
    // A column that the file's rows have a value for: of the table the import makes, or of an existing one. Which text a column takes
    // is for Edit Data's rules to say (MySqlEditValue.Read), for both kinds of table; here are only the ways to write a value that
    // files have besides: blanks around a number, +5, 1.5E-7, yes and no, a T in a time, 9:05, midnight after a date, an offset. Pure,
    // but it remembers how many digits the values for a new decimal column have, and which characters the server was asked about.
    internal sealed partial class MySqlImportColumn
    {
        // A new decimal column, as long as the values fit: decimal(38,10). The most that MySQL and MariaDB have: decimal(65,30).
        private const int UsualPrecision = 38;
        private const int UsualScale = 10;
        private const int MaxPrecision = 65;
        private const int MaxScale = 30;

        private readonly ImportColumnType? _newType;
        private readonly bool _isMariaDb;
        private readonly bool _takesDeepJson;
        // tinyint(1), which is what both servers make of boolean, and bit(1).
        private readonly bool _isBoolean;
        private readonly bool _isJson;
        // binary(n): the server fills a shorter value with zero bytes.
        private readonly long? _exactBytes;
        private int _whole;
        private int _fraction;
        private readonly HashSet<Rune> _kept = [];

        // For the table that the import makes. Every column takes NULL.
        internal MySqlImportColumn(string name, ImportColumnType type, bool isMariaDb, bool takesDeepJson = false)
        {
            _takesDeepJson = takesDeepJson;
            _newType = type;
            _isMariaDb = isMariaDb;
            _isBoolean = type == ImportColumnType.Boolean;
            _isJson = type == ImportColumnType.Jsonb;
            Edit = New(name, type, UsualScale);
            NewType = type switch
            {
                ImportColumnType.Text => "longtext",
                ImportColumnType.Integer => "int",
                ImportColumnType.BigInt => "bigint",
                ImportColumnType.Numeric => DecimalType(UsualPrecision, UsualScale),
                ImportColumnType.Boolean => "boolean",
                ImportColumnType.Date => "date",
                ImportColumnType.Timestamp or ImportColumnType.TimestampTz => "datetime(6)",
                ImportColumnType.Uuid => "char(36)",
                ImportColumnType.Jsonb => "json",
                _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown column type.")
            };
        }

        // Of an existing table.
        internal MySqlImportColumn(MySqlCopyColumn target, bool isMariaDb, bool takesDeepJson = false)
        {
            _takesDeepJson = takesDeepJson;
            _isMariaDb = isMariaDb;
            _isBoolean = target.ColumnType.StartsWith("tinyint(1)", StringComparison.OrdinalIgnoreCase) || target.ColumnType.Equals("bit(1)", StringComparison.OrdinalIgnoreCase);
            _isJson = target.Kind == MySqlEditKind.Json || target.Definition.IsJson;
            _exactBytes = target.DataType == "binary" ? target.OctetLength : null;
            Edit = target.Edit;
        }

        internal MySqlEditColumn Edit { get; private set; }

        // The type in CREATE TABLE; that of a new decimal column follows the values, so it can change with every Read. Null for a column
        // of an existing table.
        internal string? NewType { get; private set; }

        // Why the column can't take a file's values, or null.
        internal static string? Problem(MySqlCopyColumn column)
            => column.IsGenerated || column.Definition.IsRowPeriod ? $"Column {column.Name} is generated, so its values can't be imported."
                : column.Kind is MySqlEditKind.Spatial or MySqlEditKind.Vector or MySqlEditKind.Other || column.DataType == "vector" || column.HasByteMembers
                    ? $"Column {column.Name} has the type {column.ColumnType}, whose values can't be imported from a file."
                : null;

        // ---- Reading ----

        // The value in MySqlEditValue's form, or why it can't be stored as it is in the file. Both null: NULL.
        internal MySqlEditText Read(string? value)
        {
            if (value is null)
            {
                // Not left to the server: a NULL would be the current time in a timestamp on MariaDB, and the next number in an
                // auto-increment column on both.
                return new(null, Edit.Column.IsNullable ? null : "the column takes no NULL, and the file has no value here");
            }
            var read = ReadValue(MySqlEditValue.IsFreeText(Edit.Kind) && Edit.Kind != MySqlEditKind.Typed && _newType != ImportColumnType.Uuid ? value : value.Trim());
            return read.Problem is { } problem && _newType is not null ? new(null, problem + ". Choose longtext for the column to keep its values as they are") : read;
        }

        private MySqlEditText ReadValue(string text)
        {
            if (_newType is ImportColumnType.Integer or ImportColumnType.BigInt or ImportColumnType.Numeric && MoreThanANumber().IsMatch(text))
            {
                return new(null, "a number doesn't keep the 0 or the + at the beginning");
            }
            if (_isBoolean)
            {
                text = text.ToUpperInvariant() switch
                {
                    "TRUE" or "T" or "YES" or "Y" or "ON" => "1",
                    "FALSE" or "F" or "NO" or "N" or "OFF" => "0",
                    _ => text
                };
                if (_newType is not null && text is not ("0" or "1"))
                {
                    return new(null, "boolean takes true or false, yes or no, on or off, 1 or 0");
                }
            }
            if (_newType == ImportColumnType.Uuid && !Uuid().IsMatch(text))
            {
                return new(null, "a uuid is written like 6f9619ff-8b86-d011-b42d-00c04fc964ff");
            }
            // The server would say so too, but without the row.
            if (_isJson && JsonProblem(text) is { } wrong)
            {
                return new(null, wrong);
            }
            switch (Edit.Kind)
            {
                // Before a digit only: +-5 isn't a number.
                case MySqlEditKind.Integer or MySqlEditKind.Bit when text.Length > 1 && text[0] == '+' && char.IsAsciiDigit(text[1]):
                    text = text[1..];
                    break;
                case MySqlEditKind.Decimal:
                    text = Plain(text);
                    if (_newType is not null && Grow(text) is { } problem)
                    {
                        return new(null, problem);
                    }
                    break;
                case MySqlEditKind.DateTime or MySqlEditKind.Timestamp when Moment().Match(text) is { Success: true } moment:
                    var written = Written(moment);
                    if (written.Text is null)
                    {
                        return written;
                    }
                    text = written.Text;
                    break;
                // Spreadsheets write a date so. Any other time, or an offset, says more than a date keeps.
                case MySqlEditKind.Date when Moment().Match(text) is { Success: true } midnight && !midnight.Groups["zone"].Success
                    && !(midnight.Groups["time"].Value + midnight.Groups["seconds"].Value + midnight.Groups["fraction"].Value).Any(c => c is >= '1' and <= '9'):
                    text = midnight.Groups["date"].Value;
                    break;
                case MySqlEditKind.Time when ShortTime().Match(text) is { Success: true } time:
                    // Without zeros at the end of a fraction, as for a date and time: SQL Server writes a time with seven digits.
                    var seconds = !time.Groups["rest"].Success ? ":00" : time.Groups["rest"].Value.Contains('.') ? time.Groups["rest"].Value.TrimEnd('0').TrimEnd('.') : time.Groups["rest"].Value;
                    text = $"{time.Groups["sign"].Value}{time.Groups["hours"].Value.PadLeft(2, '0')}{time.Groups["minutes"].Value}{seconds}";
                    break;
            }
            var result = MySqlEditValue.Read(Edit, text);
            return _exactBytes is { } bytes && result.Text is { } hex && hex.Length / 2 - 1 != bytes
                ? new(null, string.Create(CultureInfo.InvariantCulture, $"{Edit.TypeName}({bytes}) takes exactly {bytes} bytes, and the value has {hex.Length / 2 - 1}")) : result;
        }

        // A number without + and exponent (+1.5E-7 is 0.00000015), or the text as it is.
        internal static string Plain(string text)
        {
            if (!MySqlEditValue.Real.IsMatch(text))
            {
                return text;
            }
            var (digits, exponent) = MySqlEditValue.Digits(text);
            var sign = digits.StartsWith('-') ? "-" : "";
            digits = digits[sign.Length..];
            if (exponent >= 0)
            {
                return sign + digits + new string('0', exponent);
            }
            digits = digits.PadLeft(1 - exponent, '0');
            return $"{sign}{digits[..^-exponent]}.{digits[^-exponent..]}";
        }

        // Makes a new decimal column as wide as this value and all before it need, so nothing is rounded. number: from Plain. What
        // isn't a number is for MySqlEditValue to refuse.
        private string? Grow(string number)
        {
            if (!MySqlEditValue.Real.IsMatch(number))
            {
                return null;
            }
            var point = number.IndexOf('.');
            var whole = Math.Max(_whole, (point < 0 ? number : number[..point]).TrimStart('-', '0').Length);
            var fraction = Math.Max(_fraction, point < 0 ? 0 : number.Length - point - 1);
            if (whole + fraction > MaxPrecision || fraction > MaxScale)
            {
                return "with this value the column needs more digits than a decimal can have (65, of them 30 after the point)";
            }
            (_whole, _fraction) = (whole, fraction);
            var scale = Math.Max(fraction, Math.Min(UsualScale, MaxPrecision - whole));
            if (DecimalType(Math.Max(UsualPrecision, whole + scale), scale) is var type && type != NewType)
            {
                NewType = type;
                Edit = New(Edit.Name, ImportColumnType.Numeric, scale);
            }
            return null;
        }

        private static string DecimalType(int precision, int scale) => string.Create(CultureInfo.InvariantCulture, $"decimal({precision},{scale})");

        // A date and time as MySqlEditValue reads it: a blank instead of the T, two digits for the hour, with seconds, and without zeros after the sixth digit of
        // a second. A moment is written in UTC, as Edit Data shows and writes it: a text with an offset is converted, one without is UTC.
        private MySqlEditText Written(Match moment)
        {
            var date = $"{moment.Groups["date"].Value} {moment.Groups["time"].Value.PadLeft(5, '0')}{(moment.Groups["seconds"].Success ? moment.Groups["seconds"].Value : ":00")}";
            var fraction = moment.Groups["fraction"].Value.TrimEnd('0');
            fraction = fraction.Length == 0 ? "" : "." + fraction;
            if (!moment.Groups["zone"].Success)
            {
                return new(date + fraction, null);
            }
            if (Edit.Kind != MySqlEditKind.Timestamp && _newType != ImportColumnType.TimestampTz)
            {
                return new(null, $"{Edit.TypeName} has no time zone, so the offset would be lost");
            }
            var minutes = moment.Groups["hours"].Success
                ? int.Parse(moment.Groups["hours"].Value, CultureInfo.InvariantCulture) * 60 + (moment.Groups["minutes"].Success ? int.Parse(moment.Groups["minutes"].Value, CultureInfo.InvariantCulture) : 0)
                : 0;
            if (!DateTime.TryParseExact(date, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
                || local.Ticks / TimeSpan.TicksPerMinute + (moment.Groups["sign"].Value == "-" ? minutes : -minutes) is var utc && utc is < 0 or > MaxMinutes)
            {
                return new(null, "with an offset it must be a date and time that the calendar has, in the years 1 to 9999");
            }
            return new(new DateTime(utc * TimeSpan.TicksPerMinute + local.Ticks % TimeSpan.TicksPerMinute).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + fraction, null);
        }

        // The last minute of the year 9999.
        private const long MaxMinutes = 3155378975999999999 / TimeSpan.TicksPerMinute;

        // The most levels of arrays and objects in one another that the servers take (measured). MariaDB has no limit since 12.2.
        private int JsonLevels => _takesDeepJson ? int.MaxValue : _isMariaDb ? 31 : 100;

        // Also for a copy from another database type (MySqlTransferColumn).
        internal string? JsonProblem(string text)
        {
            try
            {
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions { MaxDepth = 1000 });
                while (reader.Read())
                {
                    if (reader.TokenType is JsonTokenType.StartArray or JsonTokenType.StartObject && reader.CurrentDepth >= JsonLevels)
                    {
                        return string.Create(CultureInfo.InvariantCulture, $"its JSON has more than {JsonLevels} levels, the most that {(_isMariaDb ? "MariaDB" : "MySQL")} takes");
                    }
                    if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName && reader.ValueIsEscaped)
                    {
                        // Throws for one half of a pair (\ud800), which the servers refuse.
                        _ = reader.GetString();
                    }
                }
                return null;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return "it isn't valid JSON";
            }
        }

        // ---- Writing ----

        // text: from Read. A free text goes as bytes of utf8mb4, so no backslash, sql_mode or character set of the connection touches it;
        // everything else as Edit Data writes it.
        internal void Write(MySqlRowWriter writer, string? text)
        {
            if (text is null)
            {
                writer.Null();
            }
            else if (MySqlEditValue.IsFreeText(Edit.Kind))
            {
                // Of the same character set the column takes the bytes as its own, which is shorter.
                writer.Bytes(Encoding.UTF8.GetBytes(text), Edit.Kind == MySqlEditKind.Text && IsUtf8 ? null : "utf8mb4");
            }
            else
            {
                writer.Value(MySqlEditValue.Inline(Edit, text));
            }
        }

        internal string Literal(string? text) => text is null ? "NULL" : MySqlEditValue.IsFreeText(Edit.Kind) ? MySqlSqlLiteral.For(text) : MySqlEditValue.Inline(Edit, text);

        // ---- What only the server knows ----

        private bool IsUtf8 => Edit.CharacterSet == "utf8mb4";

        // Whether it keeps a text: some character sets have two codes for a character or mix two up, without an error, and MySQL's json
        // reads some numbers as the one next to them. Returns what to ask the server for (the text as the column would give it back, with
        // AskedText where the text goes, as bytes), and the text, to compare the answer with (Answered); null when there is nothing to
        // ask. text: from Read.
        internal (string Sql, string Text)? Question(string? text)
        {
            if (text is null)
            {
                return null;
            }
            if (Edit.Kind == MySqlEditKind.Json)
            {
                return !_isMariaDb && MySqlTableCopySql.HasUnsafeNumber(Encoding.UTF8.GetBytes(text)) ? ($"CAST(CAST({Utf8} AS JSON) AS CHAR)", text) : null;
            }
            if (Edit.Kind != MySqlEditKind.Text || IsUtf8)
            {
                return null;
            }
            // Each character once.
            var unknown = string.Concat(text.EnumerateRunes().Where(rune => !_kept.Contains(rune)).Distinct());
            return unknown.Length == 0 ? null : ($"CONVERT(CONVERT({Utf8} USING {Edit.CharacterSet}) USING utf8mb4)", unknown);
        }

        // The problem, or null.
        internal string? Answered(string asked, string? answer)
        {
            // What the servers give for a text that is longer than max_allowed_packet.
            if (string.IsNullOrEmpty(answer))
            {
                return TooLongToCheck;
            }
            if (Edit.Kind == MySqlEditKind.Json)
            {
                var options = new JsonDocumentOptions { MaxDepth = 1000 };
                using var before = JsonDocument.Parse(asked, options);
                using var after = JsonDocument.Parse(answer, options);
                return JsonElement.DeepEquals(before.RootElement, after.RootElement) ? null : "MySQL's json would keep another number than one of these";
            }
            if (answer != asked)
            {
                return $"the column's character set, {Edit.CharacterSet}, doesn't have one of its characters, or takes it for another one";
            }
            _kept.UnionWith(asked.EnumerateRunes());
            return null;
        }

        internal const string AskedText = "@text";
        private const string Utf8 = $"CONVERT({AskedText} USING utf8mb4)";

        internal const string TooLongToCheck = "it is too long for the server to check whether it would be kept as it is (max_allowed_packet)";

        // ---- The new column ----

        // As the catalog would have it.
        private MySqlEditColumn New(string name, ImportColumnType type, int scale)
        {
            var dataType = type switch
            {
                ImportColumnType.Integer => "int",
                ImportColumnType.BigInt => "bigint",
                ImportColumnType.Numeric => "decimal",
                ImportColumnType.Boolean => "tinyint",
                ImportColumnType.Date => "date",
                ImportColumnType.Timestamp or ImportColumnType.TimestampTz => "datetime",
                ImportColumnType.Uuid => "char",
                ImportColumnType.Jsonb when !_isMariaDb => "json",
                _ => "longtext"
            };
            return new MySqlEditColumn(new MySqlEditColumnRow
            {
                Name = name, DataType = dataType, ColumnType = dataType, IsNullable = true, NumericScale = type == ImportColumnType.Numeric ? scale : null,
                DateTimePrecision = 6, MaxLength = type == ImportColumnType.Uuid ? 36 : null
            }, null, _isMariaDb);
        }

        // What a new column of numbers would lose: zeros in front (a zip code, an id), and the + of a phone number (before seven digits
        // or more). An existing column of numbers was chosen by someone who knows it: there 007 is 7.
        [GeneratedRegex(@"^([+-]?0[0-9]|\+[0-9]{7,}\z)", RegexOptions.CultureInvariant)]
        private static partial Regex MoreThanANumber();

        [GeneratedRegex(@"^[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\z", RegexOptions.CultureInvariant)]
        private static partial Regex Uuid();

        // A date with a time, and maybe Z, +01, +0130 or +01:30 after it, up to 15:59 as in PostgreSQL. Everything else is MySqlEditValue's.
        [GeneratedRegex(@"^(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})[ Tt](?<time>[0-9]{1,2}:[0-9]{2})((?<seconds>:[0-9]{2})(\.(?<fraction>[0-9]+))?)?( ?(?<zone>[Zz]|(?<sign>[+-])(?<hours>0[0-9]|1[0-5])(:?(?<minutes>[0-5][0-9]))?))?\z",
            RegexOptions.CultureInvariant)]
        private static partial Regex Moment();

        // A time with one digit for the hour, or without the seconds.
        [GeneratedRegex(@"^(?<sign>-?)(?<hours>[0-9]{1,3})(?<minutes>:[0-9]{2})(?<rest>:[0-9]{2}(\.[0-9]+)?)?\z", RegexOptions.CultureInvariant)]
        private static partial Regex ShortTime();
    }
}
