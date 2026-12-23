using MDBNavigator.Providers.Abstractions.TableImport;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.SqlServer
{
    // A column that the file's rows have a value for: of the table the import makes, or of an existing one. Says which text
    // of a value SQL Server reads back as exactly that value, or why the column can't hold it: SqlServerEditValue's rules,
    // and what files have besides. Pure, but it remembers the digits of the values for a new decimal column.
    internal sealed partial class SqlServerImportColumn
    {
        // The decimal places of a new decimal column, as long as the values fit.
        private const int UsualScale = 10;
        private const int MaxPrecision = 38;

        private readonly ImportColumnType? _newType;
        private int _whole;
        private int _fraction;

        // For the table that the import makes.
        internal SqlServerImportColumn(string name, ImportColumnType type)
        {
            _newType = type;
            Target = New(name, type, UsualScale);
        }

        // Of an existing table.
        internal SqlServerImportColumn(SqlServerEditColumn target) => Target = target;

        // The type of a new decimal column follows the values, so this can change with every Read.
        internal SqlServerEditColumn Target { get; private set; }

        // The type in the temporary table. Numbers, dates and the like have at most 41 characters (Read). Read has also checked
        // the length of a text for a column with a limit, and such a type takes half the time of nvarchar(max) or less.
        internal string StagedType
            => Target is { Kind: SqlServerEditKind.UnicodeText, BaseType: not "ntext", MaxBytes: > 0 } ? string.Create(CultureInfo.InvariantCulture, $"nvarchar({Target.MaxBytes / 2})")
                : Target.Kind is SqlServerEditKind.UnicodeText or SqlServerEditKind.AnsiText or SqlServerEditKind.Xml or SqlServerEditKind.Bytes ? "nvarchar(max)" : "nvarchar(60)";

        // The expression that stores the text in the column.
        internal string Stored(string text)
            => Target.Kind == SqlServerEditKind.Bytes ? $"CONVERT(varbinary(max), {text}, 1)" : SqlServerEditValue.Assigned(Target, text);

        // The text to write, or why the value can't be stored as it is in the file. Both null: NULL.
        internal (string? Text, string? Problem) Read(string? value)
        {
            if (value is null)
            {
                return (null, Target.Column.IsNullable ? null : "the column takes no NULL, and the file has no value here");
            }
            var (text, problem) = _newType is ImportColumnType.Integer or ImportColumnType.BigInt or ImportColumnType.Numeric && MoreThanANumber().IsMatch(value.Trim())
                ? (null, "a number doesn't keep the 0 or the + at the beginning")
                : ReadValue(value);
            return (text, problem is null || _newType is null ? problem : problem + ". Choose nvarchar(max) for the column to keep its values as they are");
        }

        private (string? Text, string? Problem) ReadValue(string value)
        {
            switch (Target.Kind)
            {
                case SqlServerEditKind.Bit:
                    return value.Trim().ToUpperInvariant() switch
                    {
                        "1" or "TRUE" or "T" or "YES" or "Y" or "ON" => ("1", null),
                        "0" or "FALSE" or "F" or "NO" or "N" or "OFF" => ("0", null),
                        _ => (null, "bit takes true or false, yes or no, on or off, 1 or 0")
                    };
                case SqlServerEditKind.Decimal when _newType is not null && Digits(value.Trim()) is { } number:
                    return NewDecimal(number);
                case SqlServerEditKind.Decimal:
                    return SqlServerEditValue.Read(Target, Digits(value.Trim())?.Text ?? value);
                case SqlServerEditKind.Money:
                    return InMoneyRange(SqlServerEditValue.Read(Target, Digits(value.Trim())?.Text ?? value));
                case SqlServerEditKind.DateTimeOffset:
                    return InUtcRange(SqlServerEditValue.Read(Target, ShortOffset().Replace(value.Trim(), match => match.Value == "z" ? "Z"
                        : $"{match.Groups["hours"].Value}:{(match.Groups["minutes"].Success ? match.Groups["minutes"].Value : "00")}")));
                case SqlServerEditKind.DateTime:
                    return Within("1753-01-01", "9999-12-31", SqlServerEditValue.Read(Target, value));
                case SqlServerEditKind.SmallDateTime:
                    return Within("1900-01-01", "2079-06-06", SqlServerEditValue.Read(Target, value));
                case SqlServerEditKind.Bytes:
                    return Binary(value.Trim());
                default:
                    return SqlServerEditValue.Read(Target, value);
            }
        }

        private (string? Text, string? Problem) Within(string first, string last, (string? Text, string? Problem) read)
            => read.Text is { } text && (string.CompareOrdinal(text[..10], first) < 0 || string.CompareOrdinal(text[..10], last) > 0)
                ? (null, $"{Target.Type} takes dates from {first} to {last}") : read;

        // money and smallmoney have as many digits as a decimal(19,4) and a decimal(10,4), but not the same numbers: the server
        // refuses what is beyond them only at the INSERT, without a line and a column.
        private (string? Text, string? Problem) InMoneyRange((string? Text, string? Problem) read)
        {
            var (min, max) = Target.BaseType == "money" ? (-922337203685477.5808m, 922337203685477.5807m) : (-214748.3648m, 214748.3647m);
            return read.Text is { } text && decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) is var number && (number < min || number > max)
                ? (null, string.Create(CultureInfo.InvariantCulture, $"{Target.Type} takes numbers from {min} to {max}")) : read;
        }

        // The offset is only a way to write a moment: SQL Server also needs that moment in UTC to be in the years 1 to 9999,
        // which 0001-01-01 00:00 +14:00 and 9999-12-31 23:00 -02:00 are not. read.Text is "2026-01-22 15:19:01.785 +01:00".
        private (string? Text, string? Problem) InUtcRange((string? Text, string? Problem) read)
        {
            if (read.Text is not { } text)
            {
                return read;
            }
            var (moment, offset) = (text[..text.LastIndexOf(' ')], text[(text.LastIndexOf(' ') + 1)..]);
            var local = DateTime.ParseExact(moment[..19], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            var fraction = moment.Length > 20 ? long.Parse(moment[20..].PadRight(7, '0'), CultureInfo.InvariantCulture) : 0;
            var shift = (offset[0] == '-' ? -1 : 1) * (int.Parse(offset[1..3], CultureInfo.InvariantCulture) * 60 + int.Parse(offset[4..], CultureInfo.InvariantCulture)) * TimeSpan.TicksPerMinute;
            var utc = local.Ticks + fraction - shift;
            return utc < 0 || utc > DateTime.MaxValue.Ticks
                ? (null, $"{Target.Type} takes moments whose time in UTC (the time minus the offset) is in the years 1 to 9999") : read;
        }

        // Written as SQL Server and the result grid write it: 0x0A1B.
        private (string? Text, string? Problem) Binary(string value)
        {
            if (!Hex().IsMatch(value))
            {
                return (null, $"{Target.Type} takes bytes written like 0x0A1B");
            }
            var bytes = value.Length / 2 - 1;
            // SQL Server fills a short binary(n) with zero bytes. An image has no length.
            var isFixed = Target.BaseType == "binary";
            if (Target.BaseType != "image" && Target.MaxBytes >= 0 && (isFixed ? bytes != Target.MaxBytes : bytes > Target.MaxBytes))
            {
                return (null, string.Create(CultureInfo.InvariantCulture, $"{Target.Type} takes {(isFixed ? "exactly" : "at most")} {Target.MaxBytes} bytes, and the value has {bytes}"));
            }
            return !Target.KeepsTrailingBlanks && value.EndsWith("00", StringComparison.Ordinal)
                ? (null, "the column keeps no zero bytes at the end of a value (it was made with ANSI_PADDING OFF)") : (value, null);
        }

        // ---- Decimal numbers ----

        // The number in plain digits, without zeros around them; null when it isn't one (NaN).
        internal static string? PlainDigits(string value) => Digits(value)?.Text;

        private sealed record Number(string Sign, string Whole, string Fraction)
        {
            internal string Text => $"{Sign}{(Whole.Length == 0 ? "0" : Whole)}{(Fraction.Length == 0 ? "" : "." + Fraction)}";
        }

        // Without zeros around the digits, and without an exponent, which SQL Server's decimal doesn't read: 1.5E-7 is
        // 0.00000015. null: it isn't a number.
        private static Number? Digits(string value)
        {
            var match = AnyNumber().Match(value);
            if (!match.Success)
            {
                return null;
            }
            var (whole, fraction) = (match.Groups["whole"].Value, match.Groups["fraction"].Value);
            var exponent = match.Groups["exponent"].Success ? int.Parse(match.Groups["exponent"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : 0;
            if (exponent > 0)
            {
                fraction = fraction.PadRight(exponent, '0');
                (whole, fraction) = (whole + fraction[..exponent], fraction[exponent..]);
            }
            else if (exponent < 0)
            {
                whole = whole.PadLeft(-exponent, '0');
                (whole, fraction) = (whole[..^-exponent], whole[^-exponent..] + fraction);
            }
            (whole, fraction) = (whole.TrimStart('0'), fraction.TrimEnd('0'));
            return new Number(match.Groups["sign"].Value == "-" && whole.Length + fraction.Length > 0 ? "-" : "", whole, fraction);
        }

        // decimal(38,10), as long as all values so far fit. Otherwise as many decimal places as the longest fraction has (or as
        // the longest whole number leaves), so nothing is rounded. More than 38 digits there can't be.
        private (string? Text, string? Problem) NewDecimal(Number number)
        {
            var (whole, fraction) = (Math.Max(_whole, number.Whole.Length), Math.Max(_fraction, number.Fraction.Length));
            if (whole + fraction > MaxPrecision)
            {
                return (null, "with this value the column needs more than the 38 digits a decimal can have");
            }
            if ((whole, fraction) != (_whole, _fraction))
            {
                (_whole, _fraction) = (whole, fraction);
                Target = New(Target.Name, ImportColumnType.Numeric, Math.Min(MaxPrecision - whole, Math.Max(UsualScale, fraction)));
            }
            return (number.Text, null);
        }

        // ---- The new column ----

        private static SqlServerEditColumn New(string name, ImportColumnType type, int scale)
        {
            var typeName = type switch
            {
                ImportColumnType.Text or ImportColumnType.Jsonb => "nvarchar",
                ImportColumnType.Integer => "int",
                ImportColumnType.BigInt => "bigint",
                ImportColumnType.Numeric => "decimal",
                ImportColumnType.Boolean => "bit",
                ImportColumnType.Date => "date",
                ImportColumnType.Timestamp => "datetime2",
                ImportColumnType.TimestampTz => "datetimeoffset",
                ImportColumnType.Uuid => "uniqueidentifier",
                _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown column type.")
            };
            return new SqlServerEditColumn(new SqlServerEditColumnRow
            {
                Name = name, TypeName = typeName, BaseTypeName = typeName, IsNullable = true, IsAnsiPadded = true,
                // nvarchar(max): no text is too long, whatever comes after the rows that the type was guessed from.
                MaxLength = -1,
                Precision = MaxPrecision,
                // datetime2 and datetimeoffset with all seven digits of a second.
                Scale = (byte)(type == ImportColumnType.Numeric ? scale : 7)
            });
        }

        // What a new column of numbers would lose: zeros in front (a zip code, an id), and the + of a phone number (before seven
        // digits or more). An existing column of numbers was chosen by someone who knows it: there 007 is 7.
        [GeneratedRegex(@"^([+-]?0[0-9]|\+[0-9]{7,}\z)")]
        private static partial Regex MoreThanANumber();

        [GeneratedRegex(@"^(?<sign>[+-]?)(?=\.?[0-9])(?<whole>[0-9]*)(\.(?<fraction>[0-9]*))?([eE](?<exponent>[+-]?[0-9]{1,3}))?\z")]
        private static partial Regex AnyNumber();

        // After a time: z, +01, +0130 or +01:30.
        [GeneratedRegex(@"(?<=:[0-9]{2}(\.[0-9]+)? ?)((?<hours>[+-][0-9]{2})(:?(?<minutes>[0-9]{2}))?|z)\z")]
        private static partial Regex ShortOffset();

        [GeneratedRegex(@"^0x([0-9A-Fa-f]{2})*\z")]
        private static partial Regex Hex();
    }
}
