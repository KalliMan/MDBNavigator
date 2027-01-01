using MDBNavigator.Providers.Abstractions.TableImport;
using Oracle.ManagedDataAccess.Client;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Oracle
{
    // A column that the file's rows have a value for: of the table the import makes, or of an existing one. Which text a column takes is for Edit Data's rules to say
    // (OracleEditValue.Read), for both kinds of table; here are only the ways to write a value that files have besides: blanks around a number, yes and no, a T in a
    // time, 9:05, an offset. Pure.
    internal sealed partial class OracleImportColumn
    {
        private readonly ImportColumnType? _newType;
        private readonly bool _isUnicode;
        // BOOLEAN, and NUMBER(1), which is what people keep true and false in on older servers.
        private readonly bool _isBoolean;

        // For the table that the import makes. Every column takes NULL.
        internal OracleImportColumn(string name, ImportColumnType type, OracleSession session, OracleServerInfo server)
        {
            _newType = type;
            _isUnicode = session.IsUnicode;
            _isBoolean = type == ImportColumnType.Boolean;
            var row = type switch
            {
                ImportColumnType.Text or ImportColumnType.Jsonb => Row(name, _isUnicode ? "CLOB" : "NCLOB"),
                ImportColumnType.Integer => Row(name, "NUMBER", precision: 10, scale: 0),
                ImportColumnType.BigInt => Row(name, "NUMBER", precision: 19, scale: 0),
                ImportColumnType.Numeric => Row(name, "NUMBER"),
                ImportColumnType.Boolean => server.Major >= 23 ? Row(name, "BOOLEAN") : Row(name, "NUMBER", precision: 1, scale: 0),
                ImportColumnType.Date => Row(name, "DATE"),
                ImportColumnType.Timestamp => Row(name, "TIMESTAMP(6)", scale: 6),
                ImportColumnType.TimestampTz => Row(name, "TIMESTAMP(6) WITH TIME ZONE", scale: 6),
                ImportColumnType.Uuid => Row(name, "VARCHAR2", length: 36),
                _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown column type.")
            };
            Edit = new OracleEditColumn(row, null);
            // The digits of a second are left out: six is what the type has by itself.
            NewType = type == ImportColumnType.Uuid ? "VARCHAR2(36)" : Edit.TypeText.Replace("(6)", "");
        }

        // Of an existing table.
        internal OracleImportColumn(OracleCopyColumn target, OracleSession session)
        {
            _isUnicode = session.IsUnicode;
            _isBoolean = target.Edit.Kind == OracleEditKind.Boolean || target.Edit is { Kind: OracleEditKind.Number, Precision: 1, Scale: 0 or null };
            Edit = target.Edit;
        }

        private static OracleColumnRow Row(string name, string type, int? precision = null, int? scale = null, int length = 0)
            => new() { ColumnName = name, DataType = type, Precision = precision, Scale = scale, DataLength = length, CharLength = length, CharUsed = "B", Nullable = "Y" };

        internal OracleEditColumn Edit { get; }

        // The type in CREATE TABLE; null for a column of an existing table.
        internal string? NewType { get; }

        // Why the column can't take a file's values, or null.
        internal static string? Problem(OracleCopyColumn column)
            => column.IsVirtual ? $"Column {column.Name} is computed from others, so its values can't be imported."
                : column.Identity == "ALWAYS" ? $"Column {column.Name} is numbered by the database (GENERATED ALWAYS), so its values can't be imported."
                : column.Edit.Kind is OracleEditKind.LargeBinary or OracleEditKind.Other ? $"Column {column.Name} has the type {column.Edit.TypeText}, whose values can't be imported from a file."
                : null;

        // ---- Reading ----

        // The value in OracleEditValue's form, or why it can't be stored as it is in the file. Both null: NULL. To Oracle an empty text is NULL (spec, decision 15),
        // and an empty CLOB would be a third thing that no file can mean.
        internal OracleEditText Read(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return new(null, Edit.Column.IsNullable ? null
                    : value is null ? "the column takes no NULL, and the file has no value here"
                    : "the column takes no NULL, and to Oracle an empty text is NULL");
            }
            var isText = Edit.Kind is OracleEditKind.Text or OracleEditKind.LargeText or OracleEditKind.Json && _newType != ImportColumnType.Uuid;
            var read = ReadValue(isText ? value : value.Trim());
            return read.Problem is { } problem && _newType is not null && !isText ? new(null, $"{problem}. Choose CLOB for the column to keep its values as they are") : read;
        }

        private OracleEditText ReadValue(string text)
        {
            if (_newType is ImportColumnType.Integer or ImportColumnType.BigInt or ImportColumnType.Numeric && MoreThanANumber().IsMatch(text))
            {
                return new(null, "a number doesn't keep the 0 or the + at the beginning");
            }
            if (_newType == ImportColumnType.Uuid && !Uuid().IsMatch(text))
            {
                return new(null, "a uuid is written like 6f9619ff-8b86-d011-b42d-00c04fc964ff");
            }
            if (_isBoolean)
            {
                bool? answer = text.ToUpperInvariant() switch
                {
                    "TRUE" or "T" or "YES" or "Y" or "ON" or "1" => true,
                    "FALSE" or "F" or "NO" or "N" or "OFF" or "0" => false,
                    _ => null
                };
                if (answer is null && (_newType is not null || Edit.Kind == OracleEditKind.Boolean))
                {
                    return new(null, "it takes true or false, yes or no, on or off, 1 or 0");
                }
                if (answer is { } known)
                {
                    return new(Edit.Kind == OracleEditKind.Boolean ? (known ? "true" : "false") : known ? "1" : "0", null);
                }
            }
            if (Edit.Kind is OracleEditKind.Date or OracleEditKind.Timestamp or OracleEditKind.TimestampTz or OracleEditKind.TimestampLtz)
            {
                var moment = Written(text);
                if (moment.Text is null)
                {
                    return moment;
                }
                text = moment.Text;
                if (!IsInCalendar(text))
                {
                    return new(null, "the calendar has no such date or time");
                }
            }
            var result = OracleEditValue.Read(Edit, text);
            return result.Text is { } number && Edit.Kind == OracleEditKind.Number && TooManyDigits(number) is { } problem ? new(null, problem) : result;
        }

        // The server says it too, but older ones don't say which column it is.
        private string? TooManyDigits(string number)
        {
            if (Edit.IsFloat || Edit.Precision is not { } precision)
            {
                return null;
            }
            var (digits, exponent) = OracleEditValue.Digits(number);
            var whole = digits == "0" ? 0 : digits.TrimStart('-').Length + exponent;
            return whole > precision - (Edit.Scale ?? 0) ? $"it has more digits than {Edit.TypeText} keeps" : null;
        }

        // The server says it too, but without the column and the value. Before 1583 its calendar is another one than .NET's, and the answer is left to it.
        private static bool IsInCalendar(string canonical)
            => DayAndTime().Match(canonical) is not { Success: true } written || string.CompareOrdinal(canonical[..4], "1583") < 0
                || DateTime.TryParseExact(written.Value, ["yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        // A date and time as OracleEditValue reads it: a blank instead of the T, two digits for the hour, with seconds. A moment without an offset is UTC, as everywhere
        // in the app; one with an offset keeps it, except in a column that Oracle itself keeps in UTC (WITH LOCAL TIME ZONE).
        private OracleEditText Written(string text)
        {
            if (Moment().Match(text) is not { Success: true } moment)
            {
                // A date alone is midnight.
                return new(Edit.Kind == OracleEditKind.TimestampTz && DateOnly().IsMatch(text) ? text + " 00:00:00 +00:00" : text, null);
            }
            var date = $"{moment.Groups["date"].Value} {moment.Groups["time"].Value.PadLeft(5, '0')}{(moment.Groups["seconds"].Success ? moment.Groups["seconds"].Value : ":00")}";
            var fraction = moment.Groups["fraction"].Value.TrimEnd('0');
            fraction = fraction.Length == 0 ? "" : "." + fraction;
            var isZoned = Edit.Kind == OracleEditKind.TimestampTz;
            if (!moment.Groups["zone"].Success)
            {
                return new(date + fraction + (isZoned ? " +00:00" : ""), null);
            }
            if (!isZoned && Edit.Kind != OracleEditKind.TimestampLtz)
            {
                return new(null, $"{Edit.TypeText} has no time zone, so the offset would be lost");
            }
            var hours = moment.Groups["hours"].Success ? moment.Groups["hours"].Value : "00";
            var minutes = moment.Groups["minutes"].Success ? moment.Groups["minutes"].Value : "00";
            var sign = moment.Groups["sign"].Success ? moment.Groups["sign"].Value : "+";
            if (isZoned)
            {
                return new($"{date}{fraction} {sign}{hours}:{minutes}", null);
            }
            var offset = (int.Parse(hours, CultureInfo.InvariantCulture) * 60 + int.Parse(minutes, CultureInfo.InvariantCulture)) * (sign == "-" ? -1 : 1);
            if (!DateTime.TryParseExact(date, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
                || local.Ticks - offset * TimeSpan.TicksPerMinute is var utc && (utc < DateTime.MinValue.Ticks || utc > DateTime.MaxValue.Ticks))
            {
                return new(null, "with an offset it must be a date and time that the calendar has, in the years 1 to 9999");
            }
            return new(new DateTime(utc).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + fraction, null);
        }

        // A region's name isn't taken from a file: what it means at that moment is for the server to say, for each row.
        internal static bool HasRegion(OracleEditColumn column, string canonical) => column.Kind == OracleEditKind.TimestampTz && OracleEditValue.HasRegion(canonical);

        internal const string RegionRefused = "it has a region's name, and an import takes only offsets, such as +01:00";

        // ---- Writing ----

        // The text of Read goes as a parameter, and the server makes the value of it with the same function and format as in Edit Data.
        internal OracleWrite Write => Edit.Kind switch
        {
            OracleEditKind.LargeText or OracleEditKind.Json => new(Edit.Name, Edit.Written, Edit.IsNational ? OracleDbType.NVarchar2 : OracleDbType.Long, IsLarge: true, InServerSet: InServerSet),
            OracleEditKind.Boolean => new(Edit.Name, Edit.Written, OracleDbType.Boolean),
            _ => new(Edit.Name, Edit.Written, Edit.IsNational ? OracleDbType.NVarchar2 : OracleDbType.Varchar2, OracleEditValue.Converted(Edit, ":p"), InServerSet: InServerSet)
        };

        private bool InServerSet => !_isUnicode && !Edit.IsNational && Edit.Kind is OracleEditKind.Text or OracleEditKind.LargeText or OracleEditKind.Json;

        // What OracleRowWriter gets for a text of Read.
        internal object? Value(string? text) => text is null ? null : Edit.Kind == OracleEditKind.Boolean ? text == "true" : OracleEditValue.Sent(Edit, text);

        internal string Literal(string? text)
            => text is null ? "NULL"
                : Edit.Kind is OracleEditKind.Boolean or OracleEditKind.Number ? text.ToUpperInvariant()
                // As a number, because TO_BINARY_DOUBLE('0.5') is an error in a session that writes 0,5. NaN and Infinity have no digits and stay texts.
                : Edit.Kind is OracleEditKind.BinaryFloat or OracleEditKind.BinaryDouble && char.IsAsciiDigit(text[^1]) ? text + (Edit.Kind == OracleEditKind.BinaryFloat ? "F" : "D")
                : OracleEditValue.Converted(Edit, OracleSqlLiteral.For(OracleEditValue.Sent(Edit, text), Edit.IsNational, Edit.Kind is OracleEditKind.LargeText or OracleEditKind.Json, _isUnicode));

        // What a new column of numbers would lose: zeros in front (a zip code, an id), and the + of a phone number (before seven digits or more). An existing column of
        // numbers was chosen by someone who knows it: there 007 is 7.
        [GeneratedRegex(@"^([+-]?0[0-9]|\+[0-9]{7,}\z)", RegexOptions.CultureInvariant)]
        private static partial Regex MoreThanANumber();

        [GeneratedRegex(@"^[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\z", RegexOptions.CultureInvariant)]
        private static partial Regex Uuid();

        [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z", RegexOptions.CultureInvariant)]
        private static partial Regex DateOnly();

        [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}( [0-9]{2}:[0-9]{2}:[0-9]{2})?", RegexOptions.CultureInvariant)]
        private static partial Regex DayAndTime();

        // A date with a time, and maybe Z, +01, +0130 or +01:30 after it. Everything else is OracleEditValue's.
        [GeneratedRegex(@"^(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})[ Tt](?<time>[0-9]{1,2}:[0-9]{2})((?<seconds>:[0-9]{2})(\.(?<fraction>[0-9]+))?)?( ?(?<zone>[Zz]|(?<sign>[+-])(?<hours>0[0-9]|1[0-5])(:?(?<minutes>[0-5][0-9]))?))?\z",
            RegexOptions.CultureInvariant)]
        private static partial Regex Moment();
    }
}
