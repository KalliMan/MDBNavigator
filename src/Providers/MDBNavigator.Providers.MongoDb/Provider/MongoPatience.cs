namespace MDBNavigator.Providers.MongoDb
{
    // How long the app waits for a server that says nothing. The driver waits for an answer for ever: its time limits are for finding a
    // server and for connecting, and maxTimeMS is a request that a server may ignore. A server behind a broken network does the same as a
    // hostile one here. The time is for the whole answer, so one that sends a byte now and then doesn't get past it.
    internal static class MongoPatience
    {
        // For the first commands of a connect, the sign-in included: someone waits in front of a dialog.
        internal static readonly TimeSpan Connect = TimeSpan.FromSeconds(15);

        // For all commands of one request of the tree together. For a running command: beyond its own time limit (MongoTimeLimit).
        internal static readonly TimeSpan Answer = TimeSpan.FromSeconds(30);

        // What a timer can hold, nearly.
        private static readonly TimeSpan Longest = TimeSpan.FromDays(24);

        internal static string NoAnswer(TimeSpan limit) => FormattableString.Invariant($"The server didn't answer within {limit.TotalSeconds:N0} seconds, so the app stopped waiting.");

        // limit: null waits as long as the driver does.
        internal static async Task<T> WithinAsync<T>(TimeSpan? limit, TimeProvider clock, Func<CancellationToken, Task<T>> work, CancellationToken ct)
        {
            if (limit is not { } time)
            {
                return await work(ct);
            }
            using var timer = new CancellationTokenSource(time < Longest ? time : Longest, clock);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
            try
            {
                return await work(stop.Token);
            }
            // The driver closes the connection of a cancelled command, and may report that instead. What the server itself said stays.
            catch (Exception ex) when (timer.IsCancellationRequested && !ct.IsCancellationRequested && ex is OperationCanceledException or MongoDatabaseException { Code: 0 })
            {
                throw new MongoDatabaseException(NoAnswer(time));
            }
        }
    }
}
