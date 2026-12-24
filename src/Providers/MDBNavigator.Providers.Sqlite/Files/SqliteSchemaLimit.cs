using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Diagnostics;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    // How much a file's tables, views and triggers may cost. SQLite reads all their texts when it opens a file, also for the folder's list, and
    // keeps what it makes of them in memory: 300 views of 100 KB took 900 MB and 6 seconds each time. That is on the request's thread, before any
    // of the limits of SqliteWork. So the opening stops at a limit, and a script can't make a file that would reach it.
    internal static class SqliteSchemaLimit
    {
        // For opening a file. The texts are read one by one, and nothing asks inside one: hence the limit for a single text. With the largest one
        // on top, an opening took up to 125 MB for a moment.
        private const int MaxOpeningMemory = 64_000_000;
        private const int MaxOpeningText = 1_000_000;
        private static readonly TimeSpan MaxOpeningTime = TimeSpan.FromSeconds(5);

        // What a script may leave behind. Well below the others, so that a file at these limits still opens, also on a busy server.
        // An ordinary file with 10,000 tables of 10 columns needs 18 MB, for 2.3 MB of texts.
        internal const int MaxMemory = 32_000_000;
        internal const int MaxTexts = 4_000_000;
        internal const int MaxText = 500_000;

        internal const string FileTooLarge = "The file's tables, views, triggers and statistics (ANALYZE) need more than this server allows for opening a file: 64 MB of memory, 5 seconds, "
            + "and 1 MB for the definition of one of them. Another program can still open it, and drop what is so large.";

        internal const string ChangeTooLarge = "After this statement the file's tables, views and triggers would need more than this server allows, and others couldn't open the file any more. "
            + "The definition of one of them may have 500 KB, all together 4 MB, and SQLite may need 32 MB of memory for them. The statement was undone.";

        // SQLITE_DBSTATUS_SCHEMA_USED, which SQLitePCLRaw has no name for: the memory this connection needs for the file's tables and so on.
        // Counted by going through all of them, 34 ms with 10,000 tables.
        private static int MemoryOf(sqlite3 database)
        {
            raw.sqlite3_db_status(database, 2, out var used, out _, 0);
            return used;
        }

        // ---- Opening ----

        // Kept in a static field: SQLite calls it for as long as the handler is set, and the garbage collector must not take it.
        // It must not throw: SQLite calls it from native code.
        private static readonly delegate_progress Ask = opening => ((Opening)opening).MustEnd() ? 1 : 0;

        internal sealed class Opening(sqlite3 database)
        {
            private const int MsBetweenCounts = 50;
            // From the first question on: a file that another program has locked is waited for before that.
            private Stopwatch? _clock;
            private long _nextCount = MsBetweenCounts;

            internal bool IsTooLarge { get; private set; }

            // Set while the file is read without its statistics (SqliteStatistics). Ending their reading is no limit that was reached.
            internal bool SkipsStatistics { private get; set; }

            // What SQLite asks.
            internal bool MustEnd() => MustStop() || (SkipsStatistics && SqliteStatistics.ReadsStatistics(database));

            // Counting takes time itself, so only now and then. An ordinary file is open before the first time.
            internal bool MustStop()
            {
                _clock ??= Stopwatch.StartNew();
                if (_clock.ElapsedMilliseconds < _nextCount)
                {
                    return false;
                }
                IsTooLarge = _clock.Elapsed > MaxOpeningTime || MemoryOf(database) > MaxOpeningMemory;
                _nextCount = _clock.ElapsedMilliseconds + MsBetweenCounts;
                return IsTooLarge;
            }
        }

        // Runs the first read of a file that was just opened, with which SQLite reads all the texts.
        internal static void WhileOpening(sqlite3 database, Action<Opening> read)
        {
            var opening = new Opening(database);
            var usualText = raw.sqlite3_limit(database, raw.SQLITE_LIMIT_SQL_LENGTH, MaxOpeningText);
            // 1: asked after each text.
            raw.sqlite3_progress_handler(database, 1, Ask, opening);
            try
            {
                read(opening);
                // Without an error too: SQLite goes on without the statistics when reading them was stopped.
                if (opening.IsTooLarge || opening.MustStop())
                {
                    throw TooLarge();
                }
            }
            // The others are how SQLite names a text over this limit, or over the one of SqliteFileConnection.MaxDefinitionBytes, which it finds before it
            // has read all of the text: "malformed database schema (v) - string or blob too big".
            catch (SqliteException ex) when (opening.IsTooLarge || ex.SqliteErrorCode == raw.SQLITE_TOOBIG || ex.Message.Contains("string or blob too big", StringComparison.Ordinal))
            {
                throw TooLarge();
            }
            finally
            {
                raw.sqlite3_progress_handler(database, 0, null, null);
                raw.sqlite3_limit(database, raw.SQLITE_LIMIT_SQL_LENGTH, usualText);
            }

            static SqliteFileException TooLarge() => new(FileTooLarge, raw.SQLITE_TOOBIG);
        }

        // ---- Changing ----

        // Looks at the file after each statement of a script that makes or changes a table, view, trigger or index, before the statement is saved.
        // refusedTables: a file with all of these tables would be taken for the app's own database, and vanish for everyone.
        internal sealed class Guard(SqliteWork work, IReadOnlyCollection<string> refusedTables)
        {
            private const string Savepoint = "\"mdbnavigator\"";
            private const int ShortStatement = 10_000;

            private (long Memory, long Texts, long Text) _before = (-1, 0, 0);
            private readonly Stopwatch _sinceLast = new();
            private TimeSpan _lastTook;

            // By the statement's first word. One that got past this would be refused (SqliteStatementActions.MayChangeSchema).
            internal static bool Watches(string firstWord) => firstWord is "CREATE" or "ALTER";

            // How large it is before any change. Before a script's first statement: this reads the file, and SQLite doesn't let a transaction that
            // has read wait for the write lock, it fails at once. Again only when it hasn't been done.
            internal void Look()
            {
                if (_before.Memory < 0)
                {
                    _before = Measure();
                }
            }

            // A savepoint works inside the script's own transaction and without one. When the statement fails, the run ends and all of it is undone.
            internal void Begin()
            {
                Look();
                work.Execute($"SAVEPOINT {Savepoint}");
                work.MayChangeSchema = true;
            }

            internal void End(string firstWord, int sqlBytes)
            {
                work.MayChangeSchema = false;
                // Only temporary tables: nothing of the file has changed, and looking would keep the transaction from waiting, as above.
                if (!work.HasWriteLock)
                {
                    work.Execute($"RELEASE {Savepoint}");
                    return;
                }
                if (refusedTables.Count > 0 && refusedTables.All(Exists))
                {
                    throw new SqliteFileException($"A file with the tables {string.Join(" and ", refusedTables)} would be taken for this app's own database, "
                        + "and nobody could open it here any more. The statement was undone.", raw.SQLITE_CONSTRAINT);
                }
                // In a large file looking takes longer than a CREATE. So a script with thousands of them is at most half as fast as without, and
                // what isn't looked at meanwhile is far less than what is left between the two limits.
                if (firstWord != "CREATE" || sqlBytes > ShortStatement || !_sinceLast.IsRunning || _sinceLast.Elapsed >= _lastTook)
                {
                    var clock = Stopwatch.StartNew();
                    var after = Measure();
                    // A file that was over a limit already can still be changed, as long as it doesn't grow.
                    if ((after.Memory > MaxMemory && after.Memory > _before.Memory) || (after.Texts > MaxTexts && after.Texts > _before.Texts)
                        || (after.Text > MaxText && after.Text > _before.Text))
                    {
                        throw new SqliteFileException(ChangeTooLarge, raw.SQLITE_TOOBIG);
                    }
                    _before = after;
                    _lastTook = clock.Elapsed;
                    _sinceLast.Restart();
                }
                work.Execute($"RELEASE {Savepoint}");
            }

            private (long Memory, long Texts, long Text) Measure()
            {
                using var prepared = work.Prepare(Encoding.UTF8.GetBytes("SELECT total(octet_length(sql)), max(octet_length(sql)) FROM main.sqlite_schema"), 0, out _);
                work.Must(raw.sqlite3_step(prepared));
                return (MemoryOf(work.Database), raw.sqlite3_column_int64(prepared, 0), raw.sqlite3_column_int64(prepared, 1));
            }

            // As SqliteFileConnection.Check, without reading all names.
            private bool Exists(string table)
                => raw.sqlite3_table_column_metadata(work.Database, SqliteSchemaReader.MainSchema, table, null, out _, out _, out _, out _, out _) == raw.SQLITE_OK;
        }
    }
}
