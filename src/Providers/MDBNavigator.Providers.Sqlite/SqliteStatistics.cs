using Dapper;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Sqlite
{
    // After the texts of a file's tables SQLite reads the rows of sqlite_stat1, the statistics of ANALYZE, at every opening: also for the folder's
    // list, and on the request's thread. A program that writes the file itself can make that table's columns computed ones. Then the opening calls
    // whatever functions they name, for each row, and nothing can interrupt a function: with a table of one row it took 6 seconds, and it could
    // take hours. So a file is first read without its statistics, and again with them when their table is the one that ANALYZE makes.
    internal static partial class SqliteStatistics
    {
        // SQLitePCLRaw offers these two only for statements that it prepared itself. The library is the one it has loaded (SqliteErrorPlace).
        [DllImport(SqliteErrorPlace.Library, ExactSpelling = true)]
        private static extern nint sqlite3_next_stmt(nint database, nint statement);

        [DllImport(SqliteErrorPlace.Library, ExactSpelling = true)]
        private static extern nint sqlite3_column_name(nint statement, int column);

        // Kept in a static field: SQLite calls it for as long as the handler is set, and the garbage collector must not take it.
        // It must not throw: SQLite calls it from native code.
        private static readonly delegate_progress Ask = database => ReadsStatistics((sqlite3)database) ? 1 : 0;

        // What ANALYZE writes: names of columns and nothing else, so nothing to compute.
        [GeneratedRegex(@"\ACREATE TABLE sqlite_stat[1-4]\([a-z,]+\)\z")]
        private static partial Regex Usual();

        // Runs the first read of a file that was just opened. Before the authorizer is set, which refuses the PRAGMA. again: false for the list.
        internal static T WithoutStatistics<T>(SqliteConnection connection, Func<T> read, bool again)
        {
            var database = connection.Handle!;
            // Another library would get a connection that it didn't make. Without this lock no file is opened at all, and every test fails.
            if (raw.GetNativeLibraryName() != SqliteErrorPlace.Library)
            {
                throw new InvalidOperationException($"The SQLite library is {raw.GetNativeLibraryName()}, not {SqliteErrorPlace.Library}.");
            }
            // Once from here: a library that can't be called is an error here, but would end the app when SQLite calls the handler.
            _ = ReadsStatistics(database);
            T result;
            // 1: asked before the first row. SQLite goes on without the statistics when reading them was stopped.
            raw.sqlite3_progress_handler(database, 1, Ask, database);
            try
            {
                result = read();
            }
            finally
            {
                raw.sqlite3_progress_handler(database, 0, null, null);
            }
            if (again && AreUsual(connection))
            {
                // Only makes SQLite forget the tables it has read, and read them again at the next statement.
                SqliteException.ThrowExceptionForRC(raw.sqlite3_exec(database, "PRAGMA writable_schema = RESET;"), database);
                read();
            }
            return result;
        }

        // The statement that runs now is the newest one. While SQLite reads a file's tables it has two of its own: all of sqlite_schema, whose first
        // column is "type", and then SELECT tbl,idx,stat FROM sqlite_stat1. It keeps no text of them, so they are told apart by that column. SQLite
        // finds a column whatever the case of its letters, and names it as the table does: TBL.
        private static bool ReadsStatistics(sqlite3 database)
        {
            var statement = sqlite3_next_stmt(database.DangerousGetHandle(), 0);
            var column = statement == 0 ? null : Marshal.PtrToStringUTF8(sqlite3_column_name(statement, 0));
            return string.Equals(column, "tbl", StringComparison.OrdinalIgnoreCase) || string.Equals(column, "idx", StringComparison.OrdinalIgnoreCase);
        }

        // Whether there are statistics, all in tables as ANALYZE makes them, without an index. By the row's name: SQLite opens no file in which it
        // isn't the one in the text. The texts of other views and tables can mention the statistics.
        private static bool AreUsual(SqliteConnection connection)
        {
            var texts = connection.Query<string?>("SELECT CAST(sql AS TEXT) FROM sqlite_schema WHERE CAST(name AS TEXT) LIKE 'sqlite!_stat%' ESCAPE '!' "
                + "OR CAST(tbl_name AS TEXT) LIKE 'sqlite!_stat%' ESCAPE '!';").ToList();
            return texts.Count > 0 && texts.All(text => text is not null && Usual().IsMatch(text));
        }
    }
}
