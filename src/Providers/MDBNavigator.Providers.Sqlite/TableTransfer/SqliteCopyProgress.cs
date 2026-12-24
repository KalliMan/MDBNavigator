using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.Sqlite
{
    // Tells the caller of a copy how far it is. The rows are written on the thread of a SqliteWork, which can't await, so it only leaves the number
    // here, and somebody who can looks at it now and then.
    internal sealed class SqliteCopyProgress(Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress)
    {
        // The caller thins it out (TableCopyLimits.ProgressIntervalMs).
        private const int MsBetweenLooks = 250;

        private readonly TaskCompletionSource<TableCopyStarted> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _rows;

        // On the work's thread: the checks are over.
        internal void Start(TableCopyStarted started) => _started.TrySetResult(started);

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
