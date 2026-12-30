using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    // Fills one table with rows, a new or an existing one, in one transaction with the CREATE TABLE. For an import, and for a copy into a file.
    // Everything runs on the thread of its SqliteWork, opened to write. There is no undo: when anything throws, the work ends, its connection
    // closes with the transaction still open, and SQLite leaves nothing of it.
    // The order: Begin, Create for a new table, OpenRows, Add for each row, Save.
    internal sealed class SqliteTableFill : IDisposable
    {
        private readonly SqliteWork _work;
        private sqlite3_stmt? _insert;
        private int _maxValueBytes;

        internal SqliteTableFill(SqliteWork work) => _work = work;

        // How long Save waits for programs that still read the file. Another value only in a test.
        internal TimeSpan SavePatience { get; init; } = UsualSavePatience;
        internal static readonly TimeSpan UsualSavePatience = TimeSpan.FromSeconds(30);

        // The rows added so far.
        internal long Rows { get; private set; }

        // Whether the first row can come. An error before that is about the request, not about a row.
        internal bool IsOpen => _insert is not null;

        // Takes the file's write lock, so that what is looked at from here on stays as it is.
        internal void Begin()
        {
            // SQLite gives the lock also for a file it may only read, and would refuse the first change instead.
            if (raw.sqlite3_db_readonly(_work.Database, SqliteSchemaReader.MainSchema) != 0)
            {
                throw new InvalidScriptException(NotWritable);
            }
            _work.Execute(SqliteTableEdits.Begin);
            _work.NoWaitUntilTheEnd();
        }

        internal const string NotWritable = "This server's system user may not write this file, so nothing can be added to it. That is for the administrator to change.";

        // Asks SQLite what speaks against a CREATE TABLE, such as a name that is taken or that it keeps for itself, without running it: the message
        // for the user, or null.
        internal static string? WhyNot(SqliteWork work, string createTable, out SqliteFileException? error)
        {
            error = null;
            work.MayChangeSchema = true;
            try
            {
                using var prepared = work.Prepare(Encoding.UTF8.GetBytes(createTable), 0, out _);
                return null;
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_ERROR)
            {
                error = ex;
                return $"The table can't be made: {ex.Message}.";
            }
            finally
            {
                work.MayChangeSchema = false;
            }
        }

        // A row that refers to a later row of the same table is fine once both are in: such a table's foreign keys are asked at the end. Then an error
        // doesn't tell the row, so only for a table that needs it. Until the transaction is over.
        internal void WaitWithForeignKeysToItself(string table)
        {
            if (SqliteEditTable.Rows(_work, "SELECT 1 FROM temp.pragma_foreign_key_list(?1) WHERE \"table\" = ?1 COLLATE NOCASE LIMIT 1", table).Count > 0)
            {
                _work.Execute("PRAGMA defer_foreign_keys = ON");
            }
        }

        // sql: one CREATE TABLE of the app's own making, with a user's names in it.
        internal void Create(string sql)
        {
            // Null only for a work that can't write, and Begin has refused that.
            _work.SchemaGuard!.Begin();
            _work.Execute(sql);
            _work.SchemaGuard.End("CREATE", Encoding.UTF8.GetByteCount(sql));
        }

        // orAbort: the table's text says what to do with a row whose key is taken (ON CONFLICT REPLACE, IGNORE). Here it is an error all the same.
        internal void OpenRows(string table, IReadOnlyCollection<string> columns, bool orAbort)
        {
            var sql = Encoding.UTF8.GetBytes($"{InsertInto(table, columns, orAbort)} VALUES ({string.Join(", ", Enumerable.Range(1, columns.Count).Select(i => string.Create(CultureInfo.InvariantCulture, $"?{i}")))})");
            _maxValueBytes = SqliteValueLimit.Set(_work, sql, "INSERT");
            _insert = _work.Prepare(sql, 0, out _);
            // Once for all rows: ThrowIfMustStop then looks at the disk too, which it wouldn't after the CREATE TABLE.
            _work.SetWrites(_insert);
        }

        internal static string InsertInto(string table, IEnumerable<string> columns, bool orAbort)
            => $"INSERT {(orAbort ? "OR ABORT " : "")}INTO {SqliteIdentifier.Quote(table)} ({string.Join(", ", columns.Select(SqliteIdentifier.Quote))})";

        // One row, in the columns' order; null for NULL. A statement for each: then every error belongs to the row that was given.
        internal void Add(IReadOnlyList<SqliteValue?> values)
        {
            // SQLite asks for Stop and the limits only within a statement, and never in one as short as this.
            _work.ThrowIfMustStop();
            Rows++;
            try
            {
                for (var i = 0; i < values.Count; i++)
                {
                    _work.Must(values[i] is { } value ? SqliteTableEditor.Bind(_insert!, i + 1, value) : raw.sqlite3_bind_null(_insert, i + 1));
                }
                var result = raw.sqlite3_step(_insert);
                _work.Must(result);
                raw.sqlite3_reset(_insert);
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_TOOBIG)
            {
                throw SqliteValueLimit.TooBig(ex, _maxValueBytes);
            }
            // What a trigger does isn't counted.
            if (raw.sqlite3_changes(_work.Database) != 1)
            {
                throw new SqliteFileException("A trigger of the table left the row out (RAISE(IGNORE)).", raw.SQLITE_CONSTRAINT);
            }
        }

        // Whether the error is about the row that was added last, and not about the server or the file.
        internal static bool IsAboutTheRow(SqliteFileException error)
            => error.SqliteErrorCode is raw.SQLITE_CONSTRAINT or raw.SQLITE_TOOBIG or raw.SQLITE_MISMATCH or raw.SQLITE_ERROR or raw.SQLITE_RANGE;

        // The end. Until SQLite has saved everything, nothing is. In a file that isn't in WAL mode it needs the file for itself: it lets nobody begin to
        // read and waits 5 seconds for those who do. A COMMIT that waited in vain can be repeated. Stop ends the wait.
        // Also without OpenRows: a deletion (SqliteTableSetWriter) has no rows to write.
        internal void Save()
        {
            _insert?.Dispose();
            var clock = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    _work.Execute("COMMIT");
                    return;
                }
                catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_BUSY && clock.Elapsed < SavePatience)
                {
                    _work.ThrowIfMustStop();
                }
            }
        }

        public void Dispose() => _insert?.Dispose();
    }
}
