namespace MDBNavigator.Providers.MongoDb
{
    // The calls to FerretDB that were stopped while it worked on them. FerretDB doesn't notice that its client has gone and can't end a
    // command, so cutting the call short only hides that PostgreSQL works on under it. The call is left to end by itself instead: at the
    // latest at the time limit that went with it (MongoTimeLimit), and half a minute later for a server that says nothing (MongoPatience).
    // All says when the last of them is over, which is when the run's user may start the next one (IQueryRunner.ServerWork).
    internal sealed class MongoLeftBehind
    {
        private readonly Lock _gate = new();
        private Task _all = Task.CompletedTask;

        internal Task All { get { lock (_gate) { return _all; } } }

        // Waits for the call until ct says stop. Then the call goes on alone, and what it brings is disposed.
        internal async Task<T> AwaitAsync<T>(Task<T> call, CancellationToken ct)
        {
            try
            {
                return await call.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                var ended = EndAsync(call);
                lock (_gate)
                {
                    _all = Task.WhenAll(_all, ended);
                }
                throw;
            }
        }

        private static async Task EndAsync<T>(Task<T> call)
        {
            try
            {
                switch (await call.ConfigureAwait(false))
                {
                    case IAsyncDisposable late: await late.DisposeAsync().ConfigureAwait(false); break;
                    case IDisposable late: late.Dispose(); break;
                }
            }
            catch (Exception)
            {
                // Nobody waits for its answer, so nobody waits for its error either. All must end whatever happened.
            }
        }
    }
}
