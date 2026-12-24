using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    // What the statement that was prepared last is going to do, as SQLite itself tells it: it asks before each action whether that is allowed
    // (SqliteFileConnection.Watch). The statement's words are no safe way to know. One for each connection that may write.
    internal sealed class SqliteStatementActions
    {
        // It changes the file, and not only temporary tables. Together with sqlite3_stmt_readonly: a PRAGMA that only asks looks the same here.
        internal bool ChangesFile { get; private set; }

        // COMMIT, END or RELEASE: with it, what was changed until now may be saved.
        internal bool EndsTransaction { get; private set; }

        // Refused, because it writes SQLite's statistics by hand.
        internal bool WritesStatistics { get; private set; }

        // Set by SqliteSchemaLimit.Guard while it looks after a statement, and for an EXPLAIN. Without it no table, view, trigger or index is made or changed.
        internal bool MayChangeSchema { get; set; }

        internal void Reset() => ChangesFile = EndsTransaction = WritesStatistics = false;

        // Whether SQLite may do it. It must not throw: SQLite calls it from native code.
        // first: the name of the table and so on; what BEGIN, COMMIT and RELEASE are called; for ALTER TABLE the database.
        internal bool Allows(int action, string? first, string? database)
        {
            switch (action)
            {
                case raw.SQLITE_READ or raw.SQLITE_SELECT or raw.SQLITE_FUNCTION or raw.SQLITE_RECURSIVE:
                    return true;
                case raw.SQLITE_SAVEPOINT:
                    EndsTransaction |= first == "RELEASE";
                    return true;
                case raw.SQLITE_TRANSACTION:
                    EndsTransaction |= first == "COMMIT";
                    // BEGIN IMMEDIATE takes the file's write lock at once.
                    ChangesFile |= first == "BEGIN";
                    return true;
                case raw.SQLITE_ALTER_TABLE:
                    ChangesFile |= !IsTemporary(first);
                    return MayChangeSchema;
            }
            ChangesFile |= !IsTemporary(database);
            return action switch
            {
                // SQLite makes the table for its statistics itself, when ANALYZE runs for the first time. Nobody else can: it refuses such a name.
                raw.SQLITE_CREATE_TABLE => MayChangeSchema || IsStatistics(first),
                raw.SQLITE_CREATE_INDEX or raw.SQLITE_CREATE_TRIGGER or raw.SQLITE_CREATE_VIEW => MayChangeSchema,
                // SQLite reads these tables whole whenever the file is opened, also for the folder's list: 25 million rows took 5 seconds each time.
                // ANALYZE writes one row for each index, and doesn't ask here.
                raw.SQLITE_INSERT or raw.SQLITE_UPDATE when IsStatistics(first) => !(WritesStatistics = true),
                _ => true
            };
        }

        private static bool IsTemporary(string? database) => "temp".Equals(database, StringComparison.OrdinalIgnoreCase);

        private static bool IsStatistics(string? table) => table?.StartsWith("sqlite_stat", StringComparison.OrdinalIgnoreCase) == true;
    }
}
