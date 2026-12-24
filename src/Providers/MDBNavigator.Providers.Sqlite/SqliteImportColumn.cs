using MDBNavigator.Providers.Abstractions.TableImport;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Sqlite
{
    // A column that the file's rows have a value for: of the table the import makes, or of an existing one. SQLite takes any value in any column
    // and turns some into others without a word, so what a text of the file becomes is decided here, and the value is bound with its type. In a
    // number's column Edit Data's rules say which number keeps the text's digits (SqliteEditValue); unlike there, quotes and x'' in a text are the
    // file's own characters. Pure.
    internal sealed partial class SqliteImportColumn
    {
        private readonly ImportColumnType? _newType;
        private readonly bool _isBlob;
        private readonly bool _isBoolean;
        private readonly bool _saysNumbers;

        // For the table that the import makes. Every column takes NULL.
        internal SqliteImportColumn(string name, ImportColumnType type)
        {
            _newType = type;
            NewType = type switch
            {
                // One type for whole numbers: SQLite's have 64 bits.
                ImportColumnType.Integer or ImportColumnType.BigInt => "integer",
                ImportColumnType.Numeric => "real",
                // Not a type of SQLite's, but a name it reads as one for numbers, and other programs as what it says.
                ImportColumnType.Boolean => "boolean",
                // SQLite has no type for the others. A column declared date would be one for numbers: d >= '2024' is then true for every date.
                ImportColumnType.Text or ImportColumnType.Date or ImportColumnType.Timestamp or ImportColumnType.TimestampTz or ImportColumnType.Uuid or ImportColumnType.Jsonb => "text",
                _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown column type.")
            };
            Edit = new SqliteEditColumn(name, NewType, SqliteEditValue.AffinityOf(NewType, isStrict: false));
            _isBoolean = type == ImportColumnType.Boolean;
            _saysNumbers = Edit.Affinity != SqliteAffinity.Text;
        }

        // Of an existing table.
        internal SqliteImportColumn(SqliteEditColumn target)
        {
            Edit = target;
            _isBlob = target.Affinity == SqliteAffinity.None && target.DeclaredType.Contains("BLOB", StringComparison.OrdinalIgnoreCase);
            // What stands in parentheses isn't the type's name: enum('bit', 'byte').
            var type = target.DeclaredType.Split('(')[0];
            _isBoolean = IsForNumbers && BooleanType().IsMatch(type);
            _saysNumbers = IsForNumbers && (_isBoolean || MoneyType().IsMatch(type) || SqliteEditValue.IsDeclaredForNumbers(target.DeclaredType));
        }

        internal SqliteEditColumn Edit { get; }

        // The type in CREATE TABLE; null for a column of an existing table.
        internal string? NewType { get; }

        // Whether SQLite makes numbers of the texts in it. It does in a column declared STRING or DATE too.
        private bool IsForNumbers => Edit.Affinity is SqliteAffinity.Integer or SqliteAffinity.Real;

        // ---- Reading ----

        // The value to bind, or why it can't be stored as it is in the file: the end of a sentence, without the value. Both null: NULL.
        internal (SqliteValue? Value, string? Problem) Read(string? text)
        {
            if (text is null)
            {
                // Not left to SQLite: in the row's number a NULL is the next number, and in most other keys it is kept, in any number of rows.
                return (null, Edit.IsNullable && Edit.KeyPosition is null ? null : "the column takes no NULL, and the file has no value here");
            }
            var (value, problem) = _isBlob ? ReadBlob(text) : IsForNumbers ? ReadNumber(text) : (new SqliteValue(SqliteValueKind.Text, Text: text), null);
            return problem is not null && _newType is not null ? (null, problem + ". Choose text for the column to keep its values as they are") : (value, problem);
        }

        private (SqliteValue?, string?) ReadNumber(string text)
        {
            if (!_saysNumbers)
            {
                return ReadUnclear(Edit, text);
            }
            text = text.Trim();
            if (_isBoolean && BooleanWord(text) is { } word)
            {
                return (new(SqliteValueKind.Integer, Integer: word), null);
            }
            if (_newType == ImportColumnType.Boolean && text is not ("0" or "1"))
            {
                return (null, "boolean takes true or false, yes or no, on or off, 1 or 0");
            }
            if (!SqliteEditValue.Number.IsMatch(text))
            {
                return (null, text.Length == 0 ? "it is empty, and the column takes numbers" : "it isn't a number");
            }
            if (LeadingZero().IsMatch(text))
            {
                return (null, LeadingZeroMessage);
            }
            var read = SqliteEditValue.ReadAnyNumber(Edit, text);
            return _newType is ImportColumnType.Integer or ImportColumnType.BigInt && read.Value is { Kind: not SqliteValueKind.Integer } ? (null, "it isn't a whole number") : read;
        }

        private const string LeadingZeroMessage = "a number doesn't keep the 0 at the beginning";

        // A column whose type doesn't say that it is for numbers, though it is one to SQLite: texts stay, and a number only where it is
        // the same text again. Also for a copy (SqliteTransferColumn).
        internal static (SqliteValue? Value, string? Problem) ReadUnclear(SqliteEditColumn column, string text)
        {
            if (!SqliteEditValue.BecomesANumber(text))
            {
                return (new(SqliteValueKind.Text, Text: text), null);
            }
            var (value, problem) = SqliteEditValue.ReadAnyNumber(column, text);
            return problem is null && value!.Literal == text ? (value, null)
                : (null, $"SQLite makes a number of it in a column of the type {column.TypeName}, and the number would be written in another way");
        }

        private static long? BooleanWord(string text) => text.ToUpperInvariant() switch
        {
            "TRUE" or "T" or "YES" or "Y" or "ON" => 1,
            "FALSE" or "F" or "NO" or "N" or "OFF" => 0,
            _ => null
        };

        // As scripts and Edit Data write a blob, and as this app shows one in a result and in the CSV it makes of it.
        private static (SqliteValue?, string?) ReadBlob(string text)
            => Blob().Match(text) is { Success: true } blob ? (new(SqliteValueKind.Blob, Bytes: Convert.FromHexString(blob.Groups["hex"].ValueSpan)), null)
                : (null, "a value for a blob is written in hexadecimal digits, as 0x00FF or x'00FF'");

        // Types for numbers here, besides those that Edit Data knows (IsDeclaredForNumbers). There the user is asked to write such a number as it is
        // shown, which nobody can do for a file.
        [GeneratedRegex(@"\b((SMALL)?MONEY|CURRENCY)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex MoneyType();

        // Columns of 1 and 0, which take the words as well.
        [GeneratedRegex(@"\b(BOOL(EAN)?|BIT)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex BooleanType();

        // A zip code or an id, which would lose its zeros. A + is no reason to refuse: +1500000 is an amount as often as a phone number, and the user
        // chose a column for numbers. Only the dialog's suggestion takes it for a phone number (CsvNumberCheck).
        [GeneratedRegex(@"^[+-]?0[0-9]", RegexOptions.CultureInvariant)]
        private static partial Regex LeadingZero();

        [GeneratedRegex(@"^(0[xX](?<hex>([0-9A-Fa-f]{2})*)|[xX]'(?<hex>([0-9A-Fa-f]{2})*)')\z", RegexOptions.CultureInvariant)]
        private static partial Regex Blob();
    }
}
