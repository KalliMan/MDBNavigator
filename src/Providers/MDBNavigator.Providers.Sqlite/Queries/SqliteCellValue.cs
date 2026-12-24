using MDBNavigator.Providers.Abstractions.Queries;
using SQLitePCL;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    // What a column's cells were so far.
    [Flags]
    internal enum SqliteCellKinds { None = 0, Number = 1, Text = 2, Blob = 4 }

    // Result cells are sent to the browser as JSON. In SQLite each value has a type of its own, whatever its column is declared as, so
    // each cell is read as what it is: a number, a text or a blob. Read with the library's own calls: the driver stops a text at a zero
    // character.
    // Keep in sync with the UI type CellValue (mdb-navigator-ui/src/models/databaseCommand/result/cellValue.ts):
    // every shape produced here must be one of its cases.
    internal static class SqliteCellValue
    {
        // Above this a JavaScript number skips integers (Number.MAX_SAFE_INTEGER).
        private const long MaxSafeInteger = 9_007_199_254_740_991;

        // What a character takes at most in UTF-8, for each of UTF-16's units.
        private const int MaxBytesPerChar = 3;

        // The value of a column in the statement's current row, and its bytes in the file. bytesLeft: what the row may still take; a value
        // of more than smallValueBytes that doesn't fit is cut without being copied first (CutCellText).
        public static (object? Value, SqliteCellKinds Kind, long Bytes) Read(sqlite3_stmt statement, int column, long bytesLeft, int smallValueBytes)
        {
            switch (raw.sqlite3_column_type(statement, column))
            {
                case raw.SQLITE_INTEGER:
                    return (Integer(raw.sqlite3_column_int64(statement, column)), SqliteCellKinds.Number, sizeof(long));
                case raw.SQLITE_FLOAT:
                    return (Real(raw.sqlite3_column_double(statement, column)), SqliteCellKinds.Number, sizeof(double));
                case raw.SQLITE_TEXT:
                {
                    // First the size: asking for it makes UTF-8 of a text that the file keeps in UTF-16, and the next call then gives that.
                    var size = raw.sqlite3_column_bytes(statement, column);
                    var text = raw.sqlite3_column_blob(statement, column);
                    if (size <= smallValueBytes || size <= bytesLeft)
                    {
                        // A byte that isn't UTF-8 becomes U+FFFD.
                        return (Encoding.UTF8.GetString(text), SqliteCellKinds.Text, size);
                    }
                    var cut = CutCellText.For(Preview(text), size);
                    return (cut, SqliteCellKinds.Text, cut.Length);
                }
                case raw.SQLITE_BLOB:
                {
                    var size = raw.sqlite3_column_bytes(statement, column);
                    if (size <= smallValueBytes || size <= bytesLeft)
                    {
                        return (Hex(raw.sqlite3_column_blob(statement, column)), SqliteCellKinds.Blob, size);
                    }
                    var cut = CutCellText.For(null, size);
                    return (cut, SqliteCellKinds.Blob, cut.Length);
                }
                default:
                    return (null, SqliteCellKinds.None, 0);
            }
        }

        // Made in one piece: a blob of 10 MB is 40 MB as this text.
        internal static string Hex(ReadOnlySpan<byte> blob) => string.Create(2 + 2 * blob.Length, blob, static (text, bytes) =>
        {
            "0x".CopyTo(text);
            Convert.TryToHexString(bytes, text[2..], out _);
        });

        // As text where JavaScript would round it.
        internal static object Integer(long value)
            => value is >= -MaxSafeInteger and <= MaxSafeInteger ? value : value.ToString(CultureInfo.InvariantCulture);

        // JSON has no infinity. SQLite has no NaN: it stores NULL.
        internal static object Real(double value) => double.IsFinite(value) ? value : value.ToString(CultureInfo.InvariantCulture);

        internal static string Preview(ReadOnlySpan<byte> text)
        {
            // A character that the byte limit cuts in two is behind the last one that is kept.
            var start = Encoding.UTF8.GetString(text[..Math.Min(text.Length, (CutCellText.PreviewChars + 1) * MaxBytesPerChar)]);
            var length = Math.Min(start.Length, CutCellText.PreviewChars);
            // Half of a surrogate pair at the end is not a character.
            return start[..(length > 0 && char.IsHighSurrogate(start[length - 1]) ? length - 1 : length)];
        }

        // How the UI sorts and shows the column. Its values decide, because the declared type promises nothing: a column declared date
        // holds texts or numbers, and count(*) has no declared type at all. With both kinds, or none, SQLite's own rule for the declared
        // type (affinity) decides.
        internal static DbTypeCategory CategoryOf(SqliteCellKinds kinds, string declaredType) => kinds switch
        {
            SqliteCellKinds.Number => DbTypeCategory.Number,
            SqliteCellKinds.Text => DbTypeCategory.Text,
            SqliteCellKinds.Blob => DbTypeCategory.Binary,
            _ => ByDeclaredType(declaredType)
        };

        // https://sqlite.org/datatype3.html#determination_of_column_affinity, in its order.
        private static DbTypeCategory ByDeclaredType(string type)
        {
            return Has("INT") ? DbTypeCategory.Number
                : Has("CHAR") || Has("CLOB") || Has("TEXT") ? DbTypeCategory.Text
                : Has("BLOB") ? DbTypeCategory.Binary
                : type.Length == 0 ? DbTypeCategory.Other
                : DbTypeCategory.Number;

            bool Has(string part) => type.Contains(part, StringComparison.OrdinalIgnoreCase);
        }
    }
}
