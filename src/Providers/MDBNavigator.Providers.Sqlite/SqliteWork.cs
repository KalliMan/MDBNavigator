using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    // One piece of work that runs a user's SQL or reads a table's rows (docs/specs/sqlite.md, decision 14). SQLite works inside the
    // calls the app makes, so it gets a thread of its own, which opens the file, does everything with it and closes it. Nobody else
    // touches the connection, but for sqlite3_interrupt, which may come from any thread as long as the connection is open.
    // Stop works in two ways. The interrupt ends the statement that runs now; SQLite forgets it when none runs. The handler that SQLite
    // calls every few steps looks at the same wish, so a Stop that came between two statements ends the next one.
    // Neither reaches into a single call of a function, nor into the preparing of a statement: SQLite looks only when it jumps from one row or part to the next. The functions that
    // could take minutes are the app's own (SqliteFunctions), which do look, and SqliteScriptRun limits the others' values. If it
    // still takes more than 10 seconds, the caller goes on without the thread, which keeps its place until the call is over.
    internal sealed class SqliteWork
    {
        // Often enough that a query can't grow by much in between, seldom enough to cost nothing (docs/plans/2.13b-run-scripts.md).
        private const int StepsBetweenChecks = 100;

        // As a main thread's on Linux. A thread's default on Windows is 1.5 MB, and deeply nested SQL recurses.
        private const int StackBytes = 8 * 1024 * 1024;

        // For LIKE and GLOB, which try the whole pattern at each character of the text.
        internal const int MaxPatternBytes = 250;

        internal const string GaveUp = "SQLite didn't stop the statement within 10 seconds: it is inside one long call of a function, or still preparing it, and neither can be interrupted. "
            + "It goes on in the background until that is done, and until then it keeps one of this server's places for SQLite queries.";

        internal const string StatementTooLarge = "This statement is too large. Before SQLite runs a statement it works out all its steps, with the views, generated columns and triggers "
            + "it uses put in at each place. There may be about 1.4 million, and the memory for them is limited too (Sqlite:MaxMemoryBytes). Split the statement, or use less of them at once.";

        // Kept in a static field: SQLite calls it for as long as a connection lives, and the garbage collector must not take it.
        // It must not throw: SQLite calls it from native code.
        private static readonly delegate_progress Check = work => ((SqliteWork)work).MustStop() ? 1 : 0;

        private readonly SqliteWorkPlaces _places;
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _stopping = new();
        private readonly Lock _lock = new();
        // Null before the file is open and after it is closed: there is nothing to interrupt then. Under _lock.
        private sqlite3? _interruptible;
        private Task? _givenUp;
        // Why the handler ended the statement, when it wasn't Stop.
        private SqliteFileException? _limitReached;
        private long _statementEnds = long.MaxValue;

        private SqliteWork(SqliteWorkPlaces places)
        {
            _places = places;
        }

        // The open file, for the work itself.
        internal sqlite3 Database { get; private set; } = null!;
        internal SqliteOptions Options => _places.Options;
        // Null when SQLite's own locks keep the file as it is.
        internal SqliteFileState? ReadWithoutLock { get; private set; }

        // Cancelled by Stop, for the work's own waiting.
        internal CancellationToken Stopping => _stopping.Token;

        // Ends when the file is closed, with the error that ended the work. Await it only through EndAsync or after the work has said
        // that it is over.
        internal Task Done => _done.Task;

        // Waits for a free place, and returns when the thread has started. onWaiting: there was none.
        internal static async Task<SqliteWork> StartAsync(SqliteWorkPlaces places, SqliteFolder folder, string database, Action<SqliteWork> body,
            Action? onWaiting, CancellationToken ct)
        {
            await places.EnterAsync(onWaiting, ct);
            return Start(places, folder, database, body);
        }

        // Null when no place is free now.
        internal static SqliteWork? TryStart(SqliteWorkPlaces places, SqliteFolder folder, string database, Action<SqliteWork> body)
            => places.TryEnter() ? Start(places, folder, database, body) : null;

        // The caller has taken a place.
        private static SqliteWork Start(SqliteWorkPlaces places, SqliteFolder folder, string database, Action<SqliteWork> body)
        {
            var work = new SqliteWork(places);
            try
            {
                new Thread(() => work.Run(folder, database, body), StackBytes) { IsBackground = true, Name = "SQLite work" }.Start();
            }
            catch
            {
                places.Leave();
                throw;
            }
            return work;
        }

        private void Run(SqliteFolder folder, string database, Action<SqliteWork> body)
        {
            Exception? error = null;
            try
            {
                using var connection = folder.Open(database, out var readWithoutLock);
                ReadWithoutLock = readWithoutLock;
                Database = connection.Handle!;
                raw.sqlite3_limit(Database, raw.SQLITE_LIMIT_LENGTH, Options.MaxValueBytes);
                raw.sqlite3_limit(Database, raw.SQLITE_LIMIT_LIKE_PATTERN_LENGTH, MaxPatternBytes);
                raw.sqlite3_busy_timeout(Database, connection.DefaultTimeout * 1000);
                raw.sqlite3_progress_handler(Database, StepsBetweenChecks, Check, this);
                SqliteFunctions.Register(Database, MustStop);
                _places.Started(this);
                SetInterruptible(Database);
                try
                {
                    Stopping.ThrowIfCancellationRequested();
                    body(this);
                }
                finally
                {
                    SetInterruptible(null);
                }
            }
            catch (SqliteException ex)
            {
                // Also from what isn't a statement of the script, such as registering the functions.
                error = SqliteFileException.From(ex);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                // After the connection is closed, which gives its memory back and undoes a transaction that is still open.
                _places.Ended(this);
                _places.Leave();
            }

            if (error is null)
            {
                _done.SetResult();
            }
            else
            {
                _done.SetException(error);
                // Looked at, so that an error nobody waits for any more isn't reported as unobserved.
                _ = _done.Task.Exception;
            }
        }

        private void SetInterruptible(sqlite3? database)
        {
            lock (_lock)
            {
                _interruptible = database;
            }
        }

        // From any thread, at any time, more than once.
        internal void Stop()
        {
            lock (_lock)
            {
                if (_givenUp is not null)
                {
                    return;
                }
                _givenUp = Task.Delay(_places.GiveUpAfter);
                _stopping.Cancel();
                if (_interruptible is not null)
                {
                    raw.sqlite3_interrupt(_interruptible);
                }
            }
        }

        // Stops the work if it isn't over, and waits for its end. Throws ChangesKeptException when it doesn't come: that message must be
        // shown whatever else ended the run.
        internal async Task EndAsync()
        {
            if (!Done.IsCompleted)
            {
                Stop();
                await Task.WhenAny(Done, _givenUp!);
                if (!Done.IsCompleted)
                {
                    throw new ChangesKeptException(GaveUp, null);
                }
            }
        }

        // Called by SQLite on the work's own thread.
        private bool MustStop()
        {
            if (_stopping.IsCancellationRequested)
            {
                return true;
            }
            if (_places.MustStopForMemory(this))
            {
                _limitReached = TooMuchMemory();
                return true;
            }
            if (Environment.TickCount64 >= _statementEnds)
            {
                _limitReached = new SqliteFileException("The statement took longer than this server allows for one (QueryExecution:CommandTimeoutSeconds).", raw.SQLITE_INTERRUPT);
                return true;
            }
            return false;
        }

        private SqliteFileException TooMuchMemory() => new(
            $"The SQLite queries running on this server need more than {CutCellText.Size(Options.MaxMemoryBytes)} of memory together (Sqlite:MaxMemoryBytes), so this one was stopped. Try again in a moment.",
            raw.SQLITE_NOMEM);

        // Before each statement. 0 or null: no limit.
        internal void StartClock(int? timeoutSeconds)
            => _statementEnds = timeoutSeconds is > 0 and { } seconds ? Environment.TickCount64 + seconds * 1000L : long.MaxValue;

        // Prepares one statement. rest: what SQLite left of the text. prefixBytes: how much the app put in front of the user's text; an error's
        // place doesn't count it.
        internal sqlite3_stmt Prepare(ReadOnlySpan<byte> sql, int prefixBytes, out ReadOnlySpan<byte> rest)
        {
            var result = raw.sqlite3_prepare_v2(Database, sql, out var prepared, out rest);
            // SQLite says "out of memory" for its limit of steps too (SqliteFileConnection). Whatever it had for the statement it has given back.
            if ((result & 0xff) == raw.SQLITE_NOMEM && raw.sqlite3_memory_used() <= Options.MaxMemoryBytes)
            {
                throw new SqliteFileException(StatementTooLarge, raw.SQLITE_NOMEM);
            }
            Must(result, result == raw.SQLITE_OK ? null : SqliteErrorPlace.Of(Database, sql, prefixBytes));
            return prepared;
        }

        // Throws for any answer of SQLite's but "all right". place: for the exception.
        internal void Must(int result, int? place = null)
        {
            if (result == raw.SQLITE_OK || result == raw.SQLITE_ROW || result == raw.SQLITE_DONE)
            {
                return;
            }
            // The limit's own message instead of "interrupted".
            if ((result & 0xff) == raw.SQLITE_INTERRUPT && _limitReached is { } limit)
            {
                throw limit;
            }
            // The last lock of SqliteWorkPlaces: SQLite got no more memory.
            if ((result & 0xff) == raw.SQLITE_NOMEM)
            {
                throw TooMuchMemory();
            }
            try
            {
                SqliteException.ThrowExceptionForRC(result, Database);
            }
            catch (SqliteException ex)
            {
                throw SqliteFileException.From(ex, place);
            }
        }
    }
}
