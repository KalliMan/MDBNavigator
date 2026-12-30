using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.Sqlite
{
    // Tells the caller of a copy how far it is. The rows are written on the thread of a SqliteWork, which can't await, so it only leaves the number
    // here, and somebody who can looks at it now and then.
    internal sealed class SqliteCopyProgress(Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress)
    {
        // The caller thins it out (TableCopyLimits.ProgressIntervalMs).
        private const int MsBetweenLooks = 250;

        // How often the wait for onStarted looks whether the work has to stop.
        private const int MsBetweenStopChecks = 50;

        private readonly TaskCompletionSource<TableCopyStarted> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Set when onStarted has returned, and never when it threw.
        private readonly TaskCompletionSource _accepted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _rows;

        // On the work's thread: the checks are over. Returns only when onStarted has returned: it may throw, and then nothing may be saved. A small
        // table would otherwise be copied and committed beside it. When it throws, SqliteFillingRun stops the work, which ends the wait.
        internal void Start(SqliteWork work, TableCopyStarted started)
        {
            _started.TrySetResult(started);
            while (!_accepted.Task.Wait(MsBetweenStopChecks))
            {
                work.ThrowIfMustStop();
            }
        }

        // On the work's thread.
        internal void Report(long rows) => Interlocked.Exchange(ref _rows, rows);

        // over: ends with the work, or when nobody waits for it any more (SqliteFillingRun). False when that came before the rows.
        internal async Task<bool> StartedAsync(Task over)
        {
            if (await Task.WhenAny(_started.Task, over) != _started.Task)
            {
                return false;
            }
            await onStarted(await _started.Task);
            _accepted.TrySetResult();
            return true;
        }

        // Until then. An error of the caller's ends the copy (SqliteFillingRun).
        internal async Task FollowAsync(Task over)
        {
            while (await Task.WhenAny(over, Task.Delay(MsBetweenLooks)) != over)
            {
                await onProgress(Interlocked.Read(ref _rows));
            }
        }
    }
}
