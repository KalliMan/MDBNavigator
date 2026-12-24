using Dapper;
using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Data;

namespace MDBNavigator.Providers.Sqlite
{
    // The only place that opens a SQLite file, so no connection exists without the locks below (docs/specs/sqlite.md, decision 12).
    // SqliteOpenerTests looks for any other way to open one in this project.
    // A file of the folder must not be opened with File or FileStream either: on Linux, closing it would drop the locks that this
    // process's SQLite connections hold on that file, and another program could then write into the middle of a read.
    internal static class SqliteFileConnection
    {
        // How long a call waits for a file that another program has locked. The driver's own 30 seconds would keep a thread that long.
        // Whoever runs a user's statements waits in another way, for as long (SqliteLockWait).
        internal const int LockedTimeoutSeconds = 5;

        // The steps of the program that SQLite makes of one statement, before it runs any of it. Its own limit is 250 million, 24 bytes each. A
        // column computed from the one before twice (g2 as (g1 + g1)) doubles the program each time: with 24 of them in sqlite_stat1, which SQLite reads
        // whenever a file is opened (SqliteStatistics), opening one took 4 seconds and 1.4 GB. SQLite makes the room for them twice as large each time, so a
        // statement gets about 1.4 million in fact: an INSERT of 120,000 rows with 10 values. Large queries need some thousands.
        internal const int MaxStatementSteps = 2_000_000;

        // The longest value or row while a file is opened and its tables are read; a run has its own limit (SqliteWork). SQLite reads each table's text
        // whole, comments too, and keeps two copies for a moment: a file of 195 MB with one of 200 MB took that much for each request.
        internal const int MaxDefinitionBytes = 10_000_000;

        // The PRAGMAs that only tell something about the file or the library. What isn't here is refused, a new one of a later SQLite
        // too. Refused on purpose, among others: temp_store_directory, data_store_directory, soft_heap_limit and hard_heap_limit,
        // which change the whole process and so the app's own database; cache_size, mmap_size, temp_store, threads and
        // max_page_count, which would undo limits; database_list, which tells the file's path on the server.
        private static readonly HashSet<string> InfoPragmas = new(StringComparer.OrdinalIgnoreCase)
        {
            // Their value is a name or a number of rows, not a setting. The driver's GetSchemaTable needs index_list and index_info.
            "table_info", "table_xinfo", "table_list", "index_list", "index_info", "index_xinfo", "foreign_key_list",
            "foreign_key_check", "integrity_check", "quick_check",
            "collation_list", "compile_options", "function_list", "module_list", "pragma_list",
        };

        // These can also be set: only asking is allowed.
        private static readonly HashSet<string> ReadablePragmas = new(StringComparer.OrdinalIgnoreCase)
        {
            "application_id", "auto_vacuum", "encoding", "foreign_keys", "freelist_count", "journal_mode", "page_count", "schema_version", "user_version",
            // SQLite's own full-text search asks for these two while it answers a query.
            "data_version", "page_size", "defer_foreign_keys",
        };

        // These may also be set where the users may write. SQLite's own way to change a table needs the first
        // (https://sqlite.org/lang_altertable.html), migration scripts the others. The first two hold for this connection only, the other two
        // are numbers in the file that SQLite itself doesn't use. How a file keeps its journal (journal_mode, auto_vacuum) stays refused:
        // that is for the program the file belongs to.
        private static readonly HashSet<string> WritablePragmas = new(StringComparer.OrdinalIgnoreCase)
        {
            "foreign_keys", "defer_foreign_keys", "user_version", "application_id",
        };

        // Kept in static fields: SQLite calls them for as long as a connection lives, and the garbage collector must not take them.
        private static readonly delegate_authorizer Authorizer = (_, action, first, second, _, _) => Authorize(action, first, second, IsHarmless);
        private static readonly delegate_authorizer WritingAuthorizer = (_, action, first, second, _, _) => Authorize(action, first, second, IsHarmlessToWrite);

        private static readonly delegate_authorizer WatchingAuthorizer = (actions, action, first, second, database, _) =>
        {
            var isAllowed = Authorize(action, first, second, IsHarmlessToWrite);
            return isAllowed != raw.SQLITE_OK || ((SqliteStatementActions)actions).Allows(action, first.utf8_to_string(), database.utf8_to_string()) ? isAllowed : raw.SQLITE_DENY;
        };

        // SQLite's own switches for a file it is given as a URI.
        // Nothing changes the file: no locks, and no files made next to it.
        private const string Immutable = "?immutable=1";
        // No locks. A file in WAL mode can't be opened like this, and SQLite says so before it makes any file.
        private const string NoLock = "?nolock=1";

        // Opens a file read-only. The caller disposes the connection. SqliteFileException when the file is damaged, locked, or no
        // database. refusedTables: a file with all of these tables is the app's own database, or a copy or an older one of it, and
        // the answer is the one for a name that isn't there. Looked for in the open file itself, so no link, second name or file
        // swapped in after the folder was listed gets past it.
        internal static SqliteConnection Open(string path, IReadOnlyCollection<string> refusedTables) => Open(path, refusedTables, mayWrite: false, out _);

        // readWithoutLock: how the file looked before, when it is read as one that doesn't change, or null. Whoever reads for longer than a
        // moment asks it at the end whether that was true.
        // mayWrite: this server may change its files. The connection is read-only all the same, but a file that a program left in the middle of
        // a change, this app too, is put in order first.
        internal static SqliteConnection Open(string path, IReadOnlyCollection<string> refusedTables, bool mayWrite, out SqliteFileState? readWithoutLock)
        {
            try
            {
                return OpenAsItIs(path, refusedTables, out readWithoutLock);
            }
            catch (SqliteException ex) when (mayWrite && IsLeftInAChange(ex) && PutInOrder(path, refusedTables))
            {
                return Open(path, refusedTables, mayWrite: false, out readWithoutLock);
            }
            catch (SqliteException ex)
            {
                throw Named(ex);
            }
        }

        internal const string TooLargeToOpenMessage = "SQLite didn't get the memory to open this file. Either its tables or statistics (sqlite_stat1) are made so that reading them needs "
            + "too much, or the queries running on this server use up the memory they are allowed (Sqlite:MaxMemoryBytes). Then try again in a moment.";

        // At the limit of steps, or no memory is left for anybody. SQLite doesn't tell which.
        private static SqliteFileException Named(SqliteException error)
            => error.SqliteErrorCode == raw.SQLITE_NOMEM ? new(TooLargeToOpenMessage, raw.SQLITE_NOMEM) : SqliteFileException.From(error);

        private static bool IsLeftInAChange(SqliteException error)
            => error.SqliteExtendedErrorCode is raw.SQLITE_READONLY_ROLLBACK or raw.SQLITE_READONLY_RECOVERY || error.Message == MissingShmMessage;

        // SQLite undoes a change that was never finished, or takes over what is in the -wal file, when a connection that may write reads the
        // file. False when it couldn't, also because the app's user may not write there: the first error is then the one to show.
        private static bool PutInOrder(string path, IReadOnlyCollection<string> refusedTables)
        {
            try
            {
                using var connection = OpenAndCheck(path, null, refusedTables, write: true);
                return true;
            }
            catch (SqliteException)
            {
                return false;
            }
        }

        // Opens a file to change it; never makes one. Where the app's system user may not write the file, or not into the folder of a file in
        // WAL mode, it is opened as Open does, so that it can still be read: a change then fails with SQLite's "readonly database".
        // Never immutable: SQLite makes the -wal and -shm files of WAL mode itself, and takes them away when the last connection closes.
        internal static SqliteConnection OpenToWrite(string path, IReadOnlyCollection<string> refusedTables, out SqliteFileState? readWithoutLock)
        {
            readWithoutLock = null;
            RefuseAppTables(path, refusedTables);
            try
            {
                return OpenAndCheck(path, null, refusedTables, write: true);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is raw.SQLITE_CANTOPEN or raw.SQLITE_READONLY)
            {
                // Read below. If that fails too, its error is as good as this one.
            }
            catch (SqliteException ex)
            {
                throw Named(ex);
            }
            return Open(path, refusedTables, mayWrite: false, out readWithoutLock);
        }

        // Before the app's own database is opened in a way that could change it. Under another name in the folder (a hard link) it would get a
        // second -wal file, and SQLite would mix the two up. OpenAndCheck looks again, in the file as it is then.
        private static void RefuseAppTables(string path, IReadOnlyCollection<string> refusedTables)
        {
            try
            {
                using var connection = OpenAndCheck(path, Immutable, refusedTables);
            }
            catch (SqliteException)
            {
                // Damaged, or half changed: OpenAndCheck says it better.
            }
        }

        private static SqliteConnection OpenAsItIs(string path, IReadOnlyCollection<string> refusedTables, out SqliteFileState? readWithoutLock)
        {
            readWithoutLock = null;
            // What is next to the file is looked at before it is opened. A program that closes the file in between takes its -wal
            // and -shm files with it, and SQLite then makes both again. A folder mounted read-only rules that out.
            if (File.Exists(path + "-wal"))
            {
                // Somebody has the file open, or didn't close it properly: the newest data is in the -wal file. Without the -shm file
                // SQLite would make one, which belongs to this app's user: the file's own program could then not write any more.
                return File.Exists(path + "-shm") ? OpenAndCheck(path, null, refusedTables)
                    : throw new SqliteFileException(MissingShmMessage, raw.SQLITE_CANTOPEN);
            }
            // With no -wal file, a file in WAL mode is closed and complete. Opened in the normal way, SQLite would make both files
            // and, being read-only, leave them there (the same trouble), or fail in a folder where it can't make them.
            var before = SqliteFileState.Of(path);
            if (!IsInWalMode(path))
            {
                return OpenAndCheck(path, null, refusedTables);
            }
            readWithoutLock = before;
            return OpenAndCheck(path, Immutable, refusedTables);
        }

        internal const string MissingShmMessage =
            "The file wasn't closed properly: it has a -wal file next to it but no -shm file. Open it once with the program that writes it.";

        // Whether the folder's list shows the file: SQLite takes it for one of its own, and it isn't the app's database. Any other
        // trouble (damaged further on, locked, not readable) counts as yes, so the user finds the file and gets SQLite's message when
        // they open it. Immutable: without waiting for a lock and without making the files of WAL mode.
        // No for any error that isn't SQLite's, and when SQLite got no memory: then nothing was looked at, and a yes would show names that belong
        // to no list, the app's own database among them. One such file must not take the others from the list. Only when the memory is used up by
        // others (SqliteWorkPlaces) no file can be looked at, and the list says so.
        internal static bool IsOffered(string path, IReadOnlyCollection<string> refusedTables)
        {
            try
            {
                using var connection = OpenAndCheck(path, Immutable, refusedTables, statistics: false);
                return true;
            }
            catch (DatabaseObjectNotFoundException)
            {
                return false;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == raw.SQLITE_NOMEM && !MemoryIsUsedUp())
            {
                return false;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == raw.SQLITE_NOMEM)
            {
                throw new SqliteFileException("The SQLite queries running on this server need all the memory they are allowed (Sqlite:MaxMemoryBytes), "
                    + "so the folder's files can't be looked at. Try again in a moment.", raw.SQLITE_NOMEM);
            }
            catch (SqliteException ex)
            {
                return ex.SqliteErrorCode != raw.SQLITE_NOTADB;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Asked after the file is closed again, so what it needed itself doesn't count. Opening an ordinary file needs far less than what is left here.
        private static bool MemoryIsUsedUp()
        {
            const int enough = 64 * 1024 * 1024;
            var limit = raw.sqlite3_hard_heap_limit64(-1);
            return limit > 0 && limit - raw.sqlite3_memory_used() < enough;
        }

        // Only for a file without a -wal. It also answers "can't open" for a file that can't be read, which then fails again, with
        // the same message. The journal of a change that was never finished throws here, as it does without the switch.
        private static bool IsInWalMode(string path)
        {
            try
            {
                using var connection = OpenAndCheck(path, NoLock, []);
                return false;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == raw.SQLITE_CANTOPEN)
            {
                return true;
            }
        }

        private static SqliteConnection OpenAndCheck(string path, string? parameters, IReadOnlyCollection<string> refusedTables, bool write = false, bool statistics = true)
        {
            var connection = new SqliteConnection(ConnectionString(path, parameters, write));
            try
            {
                // On the event, so a connection that is closed and opened again gets its locks and the check again.
                connection.StateChange += (_, change) =>
                {
                    if (change.CurrentState == ConnectionState.Open)
                    {
                        try
                        {
                            Lock(connection, write);
                            // SQLite opens a file that it may not write as read-only, without a word. Reading it like that would leave the files of
                            // WAL mode next to it.
                            if (write && raw.sqlite3_db_readonly(connection.Handle, SqliteSchemaReader.MainSchema) != 0)
                            {
                                throw new SqliteFileException("The app's system user may not write the file.", raw.SQLITE_READONLY);
                            }
                            SqliteSchemaLimit.WhileOpening(connection.Handle!, opening => Check(connection, path, refusedTables, opening, statistics));
                            // After the app's own first read, which needs a PRAGMA that nobody else may use.
                            SqliteException.ThrowExceptionForRC(raw.sqlite3_set_authorizer(connection.Handle!, write ? WritingAuthorizer : Authorizer, null), connection.Handle!);
                        }
                        catch
                        {
                            // The driver leaves the connection open when this handler throws. On a reopen nothing else closes it,
                            // and it could still be read, perhaps without its locks.
                            connection.Close();
                            throw;
                        }
                    }
                };
                connection.Open();
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        // The first read of the file too: opening alone reads nothing, so a file that isn't a database, or can't be read, shows here.
        // Without tables to look for it reads the first page only.
        private static void Check(SqliteConnection connection, string path, IReadOnlyCollection<string> refusedTables, SqliteSchemaLimit.Opening opening, bool statistics)
        {
            if (refusedTables.Count == 0)
            {
                connection.ExecuteScalar("PRAGMA schema_version;");
                return;
            }
            var tables = SqliteStatistics.WithoutStatistics(connection, opening, () => connection.Query<string>("SELECT name FROM sqlite_schema WHERE type = 'table';"), again: statistics);
            if (refusedTables.Intersect(tables, StringComparer.OrdinalIgnoreCase).Count() == refusedTables.Count)
            {
                throw SqliteFolder.NotFound(Path.GetFileName(path));
            }
        }

        // The builder quotes the path, so a file name can't add a setting. parameters makes the path a URI.
        internal static string ConnectionString(string path, string? parameters, bool write = false) => new SqliteConnectionStringBuilder
        {
            DataSource = parameters is null ? path : FileUri(path) + parameters,
            // ReadWrite never makes a file; ReadWriteCreate, the driver's default, would.
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            // Nothing stays open between requests, so the administrator can replace a file.
            Pooling = false,
            // This build's default, the sqlite3 program's isn't: set, so that a later build can't change it.
            ForeignKeys = true,
            DefaultTimeout = LockedTimeoutSeconds,
        }.ConnectionString;

        // Every part escaped: a "?" in a file name would otherwise begin SQLite's own parameters.
        // Three slashes before a drive letter, and four before a Windows network path's server.
        internal static string FileUri(string path)
        {
            var escaped = string.Join('/', path.Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
            return "file://" + (escaped.StartsWith('/') ? "" : "/") + escaped;
        }

        // What keeps a statement in its file. None of it can be undone in SQL. Throws when SQLite refuses one of them.
        private static void Lock(SqliteConnection connection, bool write)
        {
            var database = connection.Handle!;
            // No attached database at all: ATTACH, VACUUM and VACUUM INTO fail.
            raw.sqlite3_limit(database, raw.SQLITE_LIMIT_ATTACHED, 0);
            raw.sqlite3_limit(database, raw.SQLITE_LIMIT_VDBE_OP, MaxStatementSteps);
            raw.sqlite3_limit(database, raw.SQLITE_LIMIT_LENGTH, MaxDefinitionBytes);
            // SQLite's own tables, and those that a virtual table keeps its data in, can't be written by hand.
            Must(raw.sqlite3_db_config(database, raw.SQLITE_DBCONFIG_DEFENSIVE, 1, out _));
            // Also the driver's default.
            Must(raw.sqlite3_enable_load_extension(database, 0));
            // Sorting, grouping and temporary tables stay in memory, where SqliteWorkPlaces can limit them. SQLite has no limit for the
            // temporary files it would write otherwise. Before the authorizer, which refuses this PRAGMA.
            Must(raw.sqlite3_exec(database, "PRAGMA temp_store = MEMORY;"));

            void Must(int result) => SqliteException.ThrowExceptionForRC(result, database);
        }

        // For a connection that a user's statements run on: the same locks, and those of SqliteStatementActions, which is told what each does.
        // Nothing where the file turned out to be read-only (OpenToWrite): there SQLite's own error is the right one.
        internal static void Watch(sqlite3 database, SqliteStatementActions actions)
        {
            if (raw.sqlite3_db_readonly(database, SqliteSchemaReader.MainSchema) == 0)
            {
                SqliteException.ThrowExceptionForRC(raw.sqlite3_set_authorizer(database, WatchingAuthorizer, actions), database);
            }
        }

        // Asked before each action of a statement, while it is prepared. It must not throw: SQLite calls it from native code.
        private static int Authorize(int action, utf8z first, utf8z second, Func<string?, string?, bool> isAllowed) => action switch
        {
            raw.SQLITE_ATTACH or raw.SQLITE_DETACH => raw.SQLITE_DENY,
            // A full-text or geometry table of the user's own opens the way to functions that nothing can interrupt (SqliteFunctions). Those
            // that are in the file can be read and changed.
            raw.SQLITE_CREATE_VTABLE => raw.SQLITE_DENY,
            raw.SQLITE_PRAGMA => isAllowed(first.utf8_to_string(), second.utf8_to_string()) ? raw.SQLITE_OK : raw.SQLITE_DENY,
            _ => raw.SQLITE_OK
        };

        internal static bool IsHarmless(string? pragma, string? value)
            => pragma is not null && (InfoPragmas.Contains(pragma) || (value is null && ReadablePragmas.Contains(pragma)));

        internal static bool IsHarmlessToWrite(string? pragma, string? value)
            => IsHarmless(pragma, value) || (pragma is not null && WritablePragmas.Contains(pragma));
    }
}
