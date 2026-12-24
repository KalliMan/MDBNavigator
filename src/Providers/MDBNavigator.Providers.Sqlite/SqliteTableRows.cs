using MDBNavigator.Providers.Abstractions;
using SQLitePCL;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    // Reads all rows of a table, for a copy: each value with its own type, null for NULL. In the table's own order, which costs no sorting.
    internal static class SqliteTableRows
    {
        // More in one row isn't held in memory. Between SQLite tables in bytes, of texts in UTF-8.
        internal const int MaxRow = 32 * 1024 * 1024;

        // Of a copy to another database type, in characters of the shared texts, as in every other type's reading half (MySqlTransferSource).
        internal static string TooLongAsText(long row) => string.Create(CultureInfo.InvariantCulture,
            $"Row {row} is too long: as text it has more than {MaxRow:N0} characters, the most that a copy to another database type takes in a row (binary data has two a byte).");

        // Runs while it is enumerated, on the work's thread. The work's connection may do other things between two rows.
        // asTexts: for a copy to another database type, which has its own way to count a row.
        internal static IEnumerable<SqliteValue?[]> Read(SqliteWork work, string table, IReadOnlyList<string> columns, bool asTexts)
        {
            // Not from an index that has all columns: SQLite would take the rows in its order.
            var sql = Encoding.UTF8.GetBytes($"SELECT {string.Join(", ", columns.Select(SqliteIdentifier.Quote))} FROM {SqliteIdentifier.Quote(table)} NOT INDEXED");
            // A connection has one limit for all of its statements: a copy within one file also inserts with it.
            var before = raw.sqlite3_limit(work.Database, raw.SQLITE_LIMIT_LENGTH, -1);
            var limit = Math.Min(before, SqliteValueLimit.Set(work, sql, "SELECT"));
            raw.sqlite3_limit(work.Database, raw.SQLITE_LIMIT_LENGTH, limit);

            using var prepared = work.Prepare(sql, 0, out _);
            for (var row = 1L; ; row++)
            {
                // SQLite asks for Stop only every so many steps, and what is done with a row can take longer than reading it.
                work.ThrowIfMustStop();
                int result;
                try
                {
                    result = raw.sqlite3_step(prepared);
                    work.Must(result);
                }
                catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_TOOBIG)
                {
                    throw SqliteValueLimit.TooBig(ex, limit);
                }
                if (result != raw.SQLITE_ROW)
                {
                    yield break;
                }
                var values = new SqliteValue?[columns.Count];
                var size = 0L;
                for (var i = 0; i < values.Length; i++)
                {
                    var type = raw.sqlite3_column_type(prepared, i);
                    var isBlob = type == raw.SQLITE_BLOB;
                    var bytes = isBlob || type == raw.SQLITE_TEXT ? raw.sqlite3_column_bytes(prepared, i) : 0;
                    // Before the value is taken out of SQLite: a character of a text has at most 3 bytes in UTF-8, one outside the basic plane is two.
                    if (size + (!asTexts ? bytes : isBlob ? 2L * bytes : bytes / 3) > MaxRow)
                    {
                        throw TooLong(row, asTexts);
                    }
                    values[i] = SqliteTableEditor.ValueOf(prepared, i);
                    size += !asTexts ? bytes : isBlob ? 2L * bytes : values[i]?.Text.Length ?? 0;
                    if (size > MaxRow)
                    {
                        throw TooLong(row, asTexts);
                    }
                }
                yield return values;
            }
        }

        private static InvalidScriptException TooLong(long row, bool asTexts)
            => new(asTexts ? TooLongAsText(row) : string.Create(CultureInfo.InvariantCulture, $"Row {row} is too long: a copy takes at most 32 MB in a row."));
    }
}
