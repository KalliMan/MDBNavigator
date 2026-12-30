using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.Sqlite
{
    // Fills a table from outside, for an import and a copy: body does it on the thread of a SqliteWork that may write, and meanwhile does what goes on next to
    // it, such as reading the rows from where they come. Says the truth about the end: stopped, failed, saved, or not known.
    internal static class SqliteFillingRun
    {
        // body: hands over the result before it saves the rows, so that it is there as soon as they are.
        // meanwhile: ends soon after its task does, which is when the work is over, or when nobody waits for it any more because SQLite doesn't answer. When it
        // throws, or ends cancelled (an OperationCanceledException of the caller's), the work is stopped, and its error is the outcome. timeout: for the wait for a free place, and noFreePlace the message when it is over.
        internal static async Task<T> RunAsync<T>(SqliteWorkPlaces places, SqliteFolder folder, string database, Action<SqliteWork, Action<T>> body, Func<Task, Task> meanwhile,
            TimeSpan timeout, string noFreePlace, CancellationToken ct)
        {
            T result = default!;
            var work = await StartAsync(places, folder, database, write: true, work => body(work, value => result = value), timeout, noFreePlace, ct);
            var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var other = meanwhile(Task.WhenAny(work.Done, left.Task));
            var failed = new TaskCompletionSource();
            _ = other.ContinueWith(_ => failed.SetResult(), CancellationToken.None, TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            try
            {
                // Not only the other one: an error of the database ends the run at once.
                await Task.WhenAny(work.Done, failed.Task, Task.Delay(Timeout.Infinite, ct));
                await work.EndAsync();
                // Over: the result, also when Stop came after the rows were saved, or the error.
                await work.Done;
                return result;
            }
            // SQLite didn't answer to Stop in time, but hadn't begun to save.
            catch (ChangesKeptException) when (!work.MayHaveSaved && ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            // The rows are there. Only the closing of the file failed or takes too long.
            catch (Exception) when (work.HasSaved)
            {
                return result;
            }
            // Whatever a stopped run throws.
            catch (Exception ex) when (ct.IsCancellationRequested && ex is not ChangesKeptException)
            {
                throw new OperationCanceledException(null, ex, ct);
            }
            // Thrown below, where it is awaited: the work only ended because of it.
            catch (Exception) when ((other.IsFaulted || other.IsCanceled) && !work.MayHaveSaved)
            {
                await other;
                throw;
            }
            finally
            {
                left.TrySetResult();
                await other.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }

        // The wait for a free place has a limit, the work itself none.
        internal static async Task<SqliteWork> StartAsync(SqliteWorkPlaces places, SqliteFolder folder, string database, bool write, Action<SqliteWork> body,
            TimeSpan timeout, string noFreePlace, CancellationToken ct)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            try
            {
                return await SqliteWork.StartAsync(places, folder, database, write, body, null, deadline.Token);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new InvalidScriptException(noFreePlace, ex);
            }
        }
    }
}
