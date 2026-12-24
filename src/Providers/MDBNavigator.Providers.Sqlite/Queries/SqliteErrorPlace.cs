using SQLitePCL;
using System.Runtime.InteropServices;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    // Where in its text a statement that SQLite couldn't prepare is wrong. SQLite knows it (sqlite3_error_offset, since 3.38), but SQLitePCLRaw
    // doesn't offer the call, so it is made here, in the library that SQLitePCLRaw has loaded already.
    internal static class SqliteErrorPlace
    {
        internal const string Library = "e_sqlite3";

        // SQLite's words when a statement ends too early. It names no place then.
        private const string EndedTooEarly = "incomplete input";

        // SQLite's words for a function that is missing in the text of the file itself, such as an index on a function of the program that made
        // the file. The place is then one in that text. A function in the user's own text is "no such function: ".
        private const string InTheFile = "unknown function: ";

        // Another library than this one would get a connection that it didn't make. And one without the function is asked once only.
        private static volatile bool _canAsk = raw.GetNativeLibraryName() == Library;

        [DllImport(Library, ExactSpelling = true)]
        private static extern int sqlite3_error_offset(nint database);

        // Right after sqlite3_prepare_v2 failed: SQLite keeps the place only until its next statement. sql: what it was given. prefixBytes: how
        // much of that the app put in front of the user's text ("EXPLAIN "). An index into that text, in UTF-16 units, or null.
        // Only for SQLITE_ERROR, which is about the statement. An error inside a view or a trigger that the statement uses has no place.
        internal static int? Of(sqlite3 database, ReadOnlySpan<byte> sql, int prefixBytes)
        {
            if (raw.sqlite3_errcode(database) != raw.SQLITE_ERROR)
            {
                return null;
            }
            var message = raw.sqlite3_errmsg(database).utf8_to_string();
            if (message.StartsWith(InTheFile, StringComparison.Ordinal))
            {
                return null;
            }
            var offset = message == EndedTooEarly ? sql.Length : Ask(database);
            return offset >= prefixBytes && offset <= sql.Length ? Encoding.UTF8.GetCharCount(sql[prefixBytes..offset]) : null;
        }

        // In bytes from the start; -1 when SQLite names no place, or can't be asked. Then the user still learns the statement and its line.
        private static int Ask(sqlite3 database)
        {
            if (!_canAsk)
            {
                return -1;
            }
            try
            {
                return sqlite3_error_offset(database.DangerousGetHandle());
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
            {
                _canAsk = false;
                return -1;
            }
        }
    }
}
