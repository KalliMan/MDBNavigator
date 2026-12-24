using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    // What all SQLite work on this server shares: how many pieces run at once, and how much memory they take together. One per app.
    // SQLite counts its memory for the whole process, never per connection, so the limit is one for all. Each piece of work reads that count
    // while it runs, and one stops when it is too high (MustStopForMemory).
    // Nobody is asked while SQLite prepares a statement, and "select x + x as x from (select x + x as x from (...))" doubles with each
    // level: 26 levels, less than 1 KB of text, need 19 GB. So there is a last lock, SQLite's own memory limit. It is the only
    // setting of this provider that reaches the whole process (with the call that undoes its trace, see Ended): once it is reached, the app's own database gets no memory either, until
    // the statement has failed. So it is far above the other limit, and set only while SQLite work runs.
    public sealed class SqliteWorkPlaces
    {
        private readonly SemaphoreSlim _free;
        private readonly Lock _lock = new();
        // In the order they started.
        private readonly List<SqliteWork> _running = [];
        private int _runningOrWaiting;
        // The one that has to stop because the memory is used up.
        private SqliteWork? _stopped;

        public SqliteWorkPlaces(SqliteOptions options)
        {
            Options = options;
            _free = new SemaphoreSlim(options.MaxConcurrentQueries);
        }

        internal SqliteOptions Options { get; }

        // How long a run waits for its thread after Stop. Another value only in a test: SqliteWork.GaveUp names this one.
        internal TimeSpan GiveUpAfter { get; init; } = TimeSpan.FromSeconds(10);

        // How long a statement, or a transaction's end, waits for others that have locked the file. Another value only in a test.
        internal TimeSpan WaitForLocks { get; init; } = TimeSpan.FromSeconds(SqliteFileConnection.LockedTimeoutSeconds);

        // Called on the work's thread between its end and the closing of the file. Only in a test.
        internal Action? BeforeClosing { get; init; }

        // What a statement that writes must leave free on the disk of the SQLite files, which is often the one the app's own database is on. From
        // the size of the disk: 500 MB, or a tenth of a small one. Another rule only in a test.
        internal Func<long, long> MinFreeDiskBytes { get; init; } = size => Math.Min(500 * 1024 * 1024, size / 10);

        // Another one only in a test.
        internal Func<DriveInfo, long> FreeDiskBytes { get; init; } = disk => disk.AvailableFreeSpace;

        // Each place can go over the memory limit once more between two questions.
        private long HardMemoryLimit => (Options.MaxConcurrentQueries + 1L) * Options.MaxMemoryBytes;

        // onWaiting is called when there is no free place. No more may wait than may work: each run that waits keeps one of the workers
        // that the queries of all server types share (QueryExecution:MaxConcurrentQueries).
        internal async Task EnterAsync(Action? onWaiting, CancellationToken ct)
        {
            // Those that run are counted too, so a place that is handed over is never counted twice.
            if (Interlocked.Increment(ref _runningOrWaiting) > 2 * Options.MaxConcurrentQueries)
            {
                Interlocked.Decrement(ref _runningOrWaiting);
                throw new SqliteNoPlaceException(Options.MaxConcurrentQueries);
            }
            try
            {
                if (!_free.Wait(0, ct))
                {
                    onWaiting?.Invoke();
                    await _free.WaitAsync(ct);
                }
            }
            catch
            {
                Interlocked.Decrement(ref _runningOrWaiting);
                throw;
            }
        }

        // Takes a place if one is free now and nobody waits for it.
        internal bool TryEnter()
        {
            if (Interlocked.Increment(ref _runningOrWaiting) <= Options.MaxConcurrentQueries && _free.Wait(0))
            {
                return true;
            }
            Interlocked.Decrement(ref _runningOrWaiting);
            return false;
        }

        internal void Leave()
        {
            Interlocked.Decrement(ref _runningOrWaiting);
            _free.Release();
        }

        internal void Started(SqliteWork work)
        {
            lock (_lock)
            {
                _running.Add(work);
                raw.sqlite3_hard_heap_limit64(HardMemoryLimit);
            }
        }

        internal void Ended(SqliteWork work)
        {
            lock (_lock)
            {
                _running.Remove(work);
                if (_running.Count == 0)
                {
                    raw.sqlite3_hard_heap_limit64(0);
                    // Once the hard limit was reached, SQLite keeps a note for the whole process that memory is nearly full, and while it
                    // does, every page cache stays at about 20 KB instead of 2 MB: the app's own database too, five times slower at lookups.
                    // Only an allocation below the limit or this call, which sets "no soft limit" again, takes the note away.
                    raw.sqlite3_soft_heap_limit64(0);
                }
                if (_stopped == work)
                {
                    _stopped = null;
                }
            }
        }

        // Asked by each piece of work, many times a second. Only one stops: the last one started, because a query that needs too much
        // memory has it within a second or two. The others are asked again when it has given its memory back. One that is inside a
        // long call doesn't answer; at twice the limit nobody waits for it any more.
        internal bool MustStopForMemory(SqliteWork work)
        {
            var used = raw.sqlite3_memory_used();
            if (used <= Options.MaxMemoryBytes)
            {
                return false;
            }
            lock (_lock)
            {
                _stopped ??= _running[^1];
                return _stopped == work || used > 2 * Options.MaxMemoryBytes;
            }
        }
    }
}
