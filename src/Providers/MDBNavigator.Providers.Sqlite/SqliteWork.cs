using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    // One piece of work that runs a user's SQL or reads a table's rows (docs/specs/sqlite.md, decision 14). SQLite works inside the
    // calls the app makes, so it gets a thread of its own, which opens the file, does everything with it and closes it. Nobody else
    // touches the connection, but for sqlite3_interrupt, which may come from any thread as long as the connection is open.
    // Stop works in three ways. The interrupt ends the statement that runs now; SQLite forgets it when none runs. The handler that SQLite
    // calls every few steps looks at the same wish, so a Stop that came between two statements ends the next one. But SQLite counts the steps
    // of each statement anew and never asks in a short one, such as an INSERT of one row: whoever runs several statements calls
    // ThrowIfMustStop before each.
    // None of them reaches into a single call of a function, nor into the preparing of a statement: SQLite looks only when it jumps from one row or part to the next. The functions that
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

        // Asking for the free space of a disk takes less than 0.1 ms on a local one.
        private const int MsBetweenDiskChecks = 250;

        internal const string GaveUp = "SQLite didn't stop the statement within 10 seconds: it is inside one long call of a function, or still preparing it, and neither can be interrupted. "
            + "It goes on in the background until that is done, and until then it keeps one of this server's places for SQLite queries.";

        internal const string StatementTooLarge = "This statement is too large. Before SQLite runs a statement it works out all its steps, with the views, generated columns and triggers "
            + "it uses put in at each place. There may be about 1.4 million, and the memory for them is limited too (Sqlite:MaxMemoryBytes). Split the statement, or use less of them at once.";

        // What a run that wrote is told as well: SQLite asks MaySave before it saves anything, and the answer is no after Stop.
        internal const string GaveUpWriting = " The file can be locked for others until then. What the statement changed is undone.";

        // When SQLite had its yes before Stop came.
        internal const string GaveUpSaving = "SQLite was already saving the statement's changes and didn't finish within 10 seconds: the server's disk doesn't answer. "
            + "So it isn't known whether they were saved. The file can be locked for others until it does.";

        internal const string StatisticsByHand = "SQLite's statistics (the sqlite_stat tables) can't be written by hand on this server: they are read whenever somebody "
            + "opens the file. Run ANALYZE to make them; DELETE and DROP TABLE take them away.";

        internal const string SavingFailed = "The disk failed while SQLite was saving the statement's changes, so it isn't known whether they were saved.";

        // Kept in a static field: SQLite calls it for as long as a connection lives, and the garbage collector must not take it.
        // It must not throw: SQLite calls it from native code.
        private static readonly delegate_progress Check = work => ((SqliteWork)work).MustStop() ? 1 : 0;
        // The same for this one. SQLite asks it before each commit, also of a single statement; any answer but 0 undoes the change.
        private static readonly delegate_commit Commit = work => ((SqliteWork)work).MaySave() ? 0 : 1;

        private readonly SqliteWorkPlaces _places;
        private readonly bool _write;
        // This work, or for a file that is only open next to its own (AlsoRead) the work that opened it: Stop and the limits are that one's.
        private readonly SqliteWork _root;
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _stopping = new();
        private readonly Lock _lock = new();
        // Null before the file is open and after it is closed: there is nothing to interrupt then. Under _lock.
        private sqlite3? _interruptible;
        private Task? _givenUp;
        // Why the handler ended the statement, when it wasn't Stop.
        private SqliteFileException? _limitReached;
        private long _statementEnds = long.MaxValue;
        private bool _statementWrites;
        // What SQLite said about the statement when it was prepared. Always empty on a connection that can't write.
        private readonly SqliteStatementActions _actions = new();
        // The statement that runs now takes the file's write lock, if a transaction doesn't have it yet.
        private bool _takesWriteLock;
        private SqliteLockWait _lockWait = null!;
        // The statement that runs now is a COMMIT, END or RELEASE. Then this is what was left of the wait before it.
        private TimeSpan? _waitBeforeEnd;
        private long _nextDiskCheck;
        // Null when nobody can say how much space is left.
        private DriveInfo? _disk;
        // The file in which SQLite keeps the changes in WAL mode until they are copied into the database.
        private string _walPath = "";
        private long _minFreeDiskBytes;
        // From SQLite's question whether it may save a change until the statement is over. Read by the thread that waits for the work.
        private volatile bool _saving;
        private volatile SqliteFileException? _savingFailed;
        private volatile bool _hasSaved;

        private SqliteWork(SqliteWorkPlaces places, bool write, SqliteWork? root = null)
        {
            _places = places;
            _write = write;
            _root = root ?? this;
        }

        // The open file, for the work itself.
        internal sqlite3 Database { get; private set; } = null!;
        internal SqliteOptions Options => _places.Options;
        // Looks after what a script makes of the file's tables. Null where nothing can be changed.
        internal SqliteSchemaLimit.Guard? SchemaGuard { get; private set; }
        // Null when SQLite's own locks keep the file as it is.
        internal SqliteFileState? ReadWithoutLock { get; private set; }

        // Cancelled by Stop, for the work's own waiting.
        internal CancellationToken Stopping => _root._stopping.Token;

        // For SqliteSchemaLimit.Guard, while it looks after a statement, for an EXPLAIN, which changes nothing, and for SqliteTableFill.WhyNot, which runs
        // none.
        internal bool MayChangeSchema { set => _actions.MayChangeSchema = value; }

        // This connection's transaction has the file's write lock, because one of its statements changed the file or was going to.
        internal bool HasWriteLock { get; private set; }

        // Ends when the file is closed, with the error that ended the work. Await it only through EndAsync or after the work has said
        // that it is over.
        internal Task Done => _done.Task;

        // Waits for a free place, and returns when the thread has started. onWaiting: there was none.
        // write: the file is opened so that it can be changed. Only for what changes it on purpose: everything else opens it read-only.
        internal static async Task<SqliteWork> StartAsync(SqliteWorkPlaces places, SqliteFolder folder, string database, bool write, Action<SqliteWork> body,
            Action? onWaiting, CancellationToken ct)
        {
            await places.EnterAsync(onWaiting, ct);
            return Start(places, folder, database, write, body);
        }

        // Null when no place is free now.
        internal static SqliteWork? TryStart(SqliteWorkPlaces places, SqliteFolder folder, string database, Action<SqliteWork> body)
            => places.TryEnter() ? Start(places, folder, database, write: false, body) : null;

        // The caller has taken a place.
        private static SqliteWork Start(SqliteWorkPlaces places, SqliteFolder folder, string database, bool write, Action<SqliteWork> body)
        {
            var work = new SqliteWork(places, write);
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

        // One call with an answer: starts the work, waits for its end and gives what the body gives. TimeoutException when the time is up, the wait
        // for a place included. ChangesKeptException when the body doesn't stop then. When only the closing of the file takes too long, the body's
        // answer counts: what it changed is saved.
        internal static async Task<T> RunAsync<T>(SqliteWorkPlaces places, SqliteFolder folder, string database, bool write, Func<SqliteWork, T> body,
            TimeSpan timeout, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            T result = default!;
            var hasResult = false;
            try
            {
                var work = await StartAsync(places, folder, database, write, work =>
                {
                    result = body(work);
                    Volatile.Write(ref hasResult, true);
                }, null, deadline.Token);
                await Task.WhenAny(work.Done, Task.Delay(Timeout.Infinite, deadline.Token));
                await work.EndAsync();
                // Over: the result, also when it came in the last moment, or the error.
                await work.Done;
                return result;
            }
            catch (ChangesKeptException) when (Volatile.Read(ref hasResult))
            {
                return result;
            }
            catch (Exception ex) when (deadline.IsCancellationRequested && ex is OperationCanceledException or SqliteFileException { SqliteErrorCode: raw.SQLITE_INTERRUPT })
            {
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException(null, ex);
            }
        }

        private void Run(SqliteFolder folder, string database, Action<SqliteWork> body)
        {
            Exception? error = null;
            try
            {
                using var connection = Open(folder, database);
                using var lockWait = _lockWait;
                if (_write)
                {
                    raw.sqlite3_commit_hook(Database, Commit, this);
                    FindDisk(connection.DataSource);
                    SqliteFileConnection.Watch(Database, _actions);
                    SchemaGuard = new SqliteSchemaLimit.Guard(this, folder.RefusedTables);
                }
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
                _places.BeforeClosing?.Invoke();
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

        // With the limits that every file gets. The caller closes it, after _lockWait.
        private SqliteConnection Open(SqliteFolder folder, string database)
        {
            var connection = folder.Open(database, _write, out var readWithoutLock);
            try
            {
                ReadWithoutLock = readWithoutLock;
                Database = connection.Handle!;
                raw.sqlite3_limit(Database, raw.SQLITE_LIMIT_LENGTH, Options.MaxValueBytes);
                raw.sqlite3_limit(Database, raw.SQLITE_LIMIT_LIKE_PATTERN_LENGTH, MaxPatternBytes);
                _lockWait = new SqliteLockWait(Database, _places.WaitForLocks, Stopping);
                raw.sqlite3_progress_handler(Database, StepsBetweenChecks, Check, this);
                SqliteFunctions.Register(Database, MustStop);
                return connection;
            }
            catch
            {
                _lockWait?.Dispose();
                connection.Dispose();
                throw;
            }
        }

        // Opens a second file to read it, on this work's thread, while body runs: the source of a copy from file to file. It has no place of its own, because
        // two copies that each had one place would wait for each other's second one for ever. It waits for locks as long as the first one, because its
        // transaction is another. A Stop reaches it through the handlers; the interrupt is only for the work's own file.
        internal void AlsoRead(SqliteFolder folder, string database, Action<SqliteWork> body)
        {
            var second = new SqliteWork(_places, write: false, this);
            using var connection = second.Open(folder, database);
            using var lockWait = second._lockWait;
            body(second);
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

        // Under the lock that Stop takes: either Stop came first and nothing is saved, or SQLite saves and _saving says so.
        // The disk is asked once more, however short ago the last time was: in WAL mode the changes need their room a second time now.
        private bool MaySave()
        {
            if (DiskIsFull(atOnce: true))
            {
                return false;
            }
            lock (_lock)
            {
                return _saving = !_stopping.IsCancellationRequested;
            }
        }

        // A commit of this work went well. What the work does after that, such as closing the file, takes nothing back.
        internal bool HasSaved => _hasSaved;

        // After a ChangesKeptException: whether a change is saved or may be. If not, none will be any more: Stop came before SQLite asked MaySave.
        // In this order, because Finish sets them in the other one.
        internal bool MayHaveSaved => _saving || _savingFailed is not null || _hasSaved;

        // Stops the work if it isn't over, and waits for its end. Throws ChangesKeptException when it doesn't come, or when nobody knows whether
        // a change was saved: that message must be shown whatever else ended the run.
        internal async Task EndAsync()
        {
            if (!Done.IsCompleted)
            {
                Stop();
                await Task.WhenAny(Done, _givenUp!);
                if (!Done.IsCompleted)
                {
                    throw new ChangesKeptException(_saving ? GaveUpSaving : _write ? GaveUp + GaveUpWriting : GaveUp, null);
                }
            }
            if (_savingFailed is { } error)
            {
                throw new ChangesKeptException(SavingFailed, error);
            }
        }

        // Before each of several statements: a short one ends before SQLite asks MustStop, so neither Stop nor a limit would ever be seen.
        internal void ThrowIfMustStop()
        {
            if (MustStop())
            {
                Stopping.ThrowIfCancellationRequested();
                throw _root._limitReached!;
            }
        }

        // Called by SQLite on the work's own thread.
        private bool MustStop()
        {
            if (_root != this)
            {
                return _root.MustStop();
            }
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
            return _statementWrites && DiskIsFull();
        }

        // For a look that is worth only so much time. False when the time was over first; what look has found until then counts.
        internal bool TryWithin(TimeSpan time, Action look)
        {
            _root._statementEnds = Environment.TickCount64 + (long)time.TotalMilliseconds;
            try
            {
                look();
                return true;
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_INTERRUPT && !Stopping.IsCancellationRequested)
            {
                return false;
            }
            finally
            {
                _root._statementEnds = long.MaxValue;
            }
        }

        // .NET takes a path for the disk on Windows only with a drive letter, and tells nothing about a network folder.
        private void FindDisk(string path)
        {
            try
            {
                var disk = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(path)! : path);
                _minFreeDiskBytes = _places.MinFreeDiskBytes(disk.TotalSize);
                _disk = disk;
                _walPath = path + "-wal";
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                // Nobody can say, so nothing is checked.
            }
        }

        // Asked while a statement runs, and before each one: many short ones could fill a disk without ever being asked.
        private bool DiskIsFull(bool atOnce = false)
        {
            if (!atOnce && Environment.TickCount64 < _nextDiskCheck)
            {
                return false;
            }
            _nextDiskCheck = Environment.TickCount64 + MsBetweenDiskChecks;
            if (FreeBytes() is not var (free, wal) || free - wal >= _minFreeDiskBytes)
            {
                return false;
            }
            var reserve = CutCellText.Size(_minFreeDiskBytes);
            _limitReached = new SqliteFileException(free < _minFreeDiskBytes
                ? $"The disk with this server's SQLite files has less than {reserve} left, so the statement was stopped and its changes undone."
                : $"The file's -wal file has {CutCellText.Size(wal)}, which may be needed once more on the disk, in the file itself, and less than {reserve} would be left then. "
                    + "So the statement was stopped and its changes undone. The -wal file goes when the last program closes the file.", raw.SQLITE_FULL);
            return true;
        }

        // Called from native code, so it must not throw.
        // What is in the -wal file is counted as used twice: SQLite copies it into the database after a commit. The file keeps its size after
        // that until the last connection closes, so for a while this can be too careful.
        private (long Free, long Wal)? FreeBytes()
        {
            try
            {
                return _disk is null ? null : (_places.FreeDiskBytes(_disk), new FileInfo(_walPath) is { Exists: true } wal ? wal.Length : 0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private SqliteFileException TooMuchMemory() => new(
            $"The SQLite queries running on this server need more than {CutCellText.Size(Options.MaxMemoryBytes)} of memory together (Sqlite:MaxMemoryBytes), so this one was stopped. Try again in a moment.",
            raw.SQLITE_NOMEM);

        // Before each statement. 0 or null: no limit.
        internal void StartClock(int? timeoutSeconds)
        {
            _statementEnds = timeoutSeconds is > 0 and { } seconds ? Environment.TickCount64 + seconds * 1000L : long.MaxValue;
            // The one before was another statement.
            _statementWrites = false;
        }

        // After it is prepared, before it runs, with no other prepared in between: whether it can change something. A statement that only reads
        // needs no space on the disk. For SQLite a temporary table is a change too.
        // The end of a transaction may wait for others as long as its beginning (Prepare), however much of that is used up.
        internal void SetWrites(sqlite3_stmt prepared)
        {
            // An EXPLAIN gets the answers of the statement that it only explains.
            var runs = raw.sqlite3_stmt_isexplain(prepared) == 0;
            _statementWrites = runs && raw.sqlite3_stmt_readonly(prepared) == 0;
            _takesWriteLock = _statementWrites && _actions.ChangesFile;
            _waitBeforeEnd = null;
            if (runs && _actions.EndsTransaction)
            {
                _waitBeforeEnd = _lockWait.Left;
                _lockWait.Refill();
            }
            if (_statementWrites && _write && DiskIsFull())
            {
                throw _limitReached!;
            }
        }

        // For a transaction of the app's own that has the file's write lock: until its COMMIT, which gets a new wait, nothing waits for those who still
        // read. SQLite would only like to write into the file what outgrows its cache, and keeps it in memory when it can't.
        internal void NoWaitUntilTheEnd() => _lockWait.Left = TimeSpan.Zero;

        // Ends a statement that went well until here. A statement that isn't read to its end commits only now, so its answer says whether the
        // change was saved: a foreign key that is checked at the end, a locked file, a full disk. Disposing would lose that answer.
        internal void Finish(sqlite3_stmt prepared)
        {
            Must(raw.sqlite3_finalize(prepared));
            if (_saving)
            {
                // Before _saving goes: another thread must never find neither (MayHaveSaved).
                _hasSaved = true;
                _saving = false;
            }
            var isInTransaction = raw.sqlite3_get_autocommit(Database) == 0;
            HasWriteLock = (HasWriteLock || _takesWriteLock) && isInTransaction;
            _takesWriteLock = false;
            // A RELEASE inside a transaction ends nothing. With a new wait after each, a script with many savepoints would wait as many times.
            if (isInTransaction && _waitBeforeEnd is { } left)
            {
                _lockWait.Left = left;
            }
            _waitBeforeEnd = null;
        }

        // Prepares one statement. rest: what SQLite left of the text. prefixBytes: how much the app put in front of the user's text; an error's
        // place doesn't count it. Outside a transaction each statement may wait for others anew; inside one, all of them share one wait.
        internal sqlite3_stmt Prepare(ReadOnlySpan<byte> sql, int prefixBytes, out ReadOnlySpan<byte> rest)
        {
            _actions.Reset();
            if (raw.sqlite3_get_autocommit(Database) != 0)
            {
                _lockWait.Refill();
            }
            var result = raw.sqlite3_prepare_v2(Database, sql, out var prepared, out rest);
            // SQLite says "out of memory" for its limit of steps too (SqliteFileConnection). Whatever it had for the statement it has given back.
            if ((result & 0xff) == raw.SQLITE_NOMEM && raw.sqlite3_memory_used() <= Options.MaxMemoryBytes)
            {
                throw new SqliteFileException(StatementTooLarge, raw.SQLITE_NOMEM);
            }
            if (result == raw.SQLITE_AUTH && _actions.WritesStatistics)
            {
                // Not SQLITE_AUTH, whose hint is about other things (SqliteErrorDescriber).
                throw new SqliteFileException(StatisticsByHand, raw.SQLITE_CONSTRAINT);
            }
            Must(result, result == raw.SQLITE_OK ? null : SqliteErrorPlace.Of(Database, sql, prefixBytes));
            return prepared;
        }

        // One of the app's own statements that gives no rows, such as BEGIN IMMEDIATE.
        internal void Execute(string sql)
        {
            using var prepared = Prepare(Encoding.UTF8.GetBytes(sql), 0, out _);
            SetWrites(prepared);
            Must(raw.sqlite3_step(prepared));
            Finish(prepared);
        }

        // Throws for any answer of SQLite's but "all right". place: for the exception.
        internal void Must(int result, int? place = null)
        {
            if (result == raw.SQLITE_OK || result == raw.SQLITE_ROW || result == raw.SQLITE_DONE)
            {
                return;
            }
            // The limit's own message instead of "interrupted".
            if ((result & 0xff) == raw.SQLITE_INTERRUPT && _root._limitReached is { } limit)
            {
                throw limit;
            }
            // Stop ended the wait for a lock (SqliteLockWait). Nothing was saved.
            if ((result & 0xff) == raw.SQLITE_BUSY && Stopping.IsCancellationRequested)
            {
                _saving = false;
                Stopping.ThrowIfCancellationRequested();
            }
            // Commit's no: the disk, or Stop. The run is reported as stopped then. SQLite answers with the short number, 19.
            if ((result & 0xff) == raw.SQLITE_CONSTRAINT && raw.sqlite3_extended_errcode(Database) == raw.SQLITE_CONSTRAINT_COMMITHOOK)
            {
                if (_limitReached is { } reached)
                {
                    throw reached;
                }
                throw new SqliteFileException("The statement was stopped before its changes were saved.", raw.SQLITE_INTERRUPT);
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
                var error = SqliteFileException.From(ex, place);
                if (_saving && error.SqliteErrorCode == raw.SQLITE_IOERR)
                {
                    _savingFailed = error;
                }
                // SQLite undid the change.
                _saving = false;
                throw error;
            }
        }
    }
}
