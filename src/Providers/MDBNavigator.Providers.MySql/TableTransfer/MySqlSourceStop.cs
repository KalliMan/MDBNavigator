using MySqlConnector;

namespace MDBNavigator.Providers.MySql
{
    // Stop for the statements of a source that is copied to another database type (MySqlTransferSource). The driver ends a statement
    // when the token it was given is cancelled: it sends KILL QUERY over a second connection. Two things of that aren't left to it:
    // - It connects on the thread that cancels the token. So it gets a token of its own, which is cancelled on another thread: who
    //   stops never waits for the network.
    // - When the server has gone silent, the second connection gets no answer either, and a statement without a time limit then never
    //   ends (tried). So after some seconds nobody waits for it any more, and the connection is closed when it has ended.
    internal sealed class MySqlSourceStop : IAsyncDisposable
    {
        // How long the server may take to end a statement when it is asked to.
        internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

        private readonly MySqlClient _client;
        private readonly CancellationToken _ct;
        private readonly CancellationTokenSource _driver = new();
        private readonly TaskCompletionSource _patienceIsOver = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenRegistration _registration;

        public MySqlSourceStop(MySqlClient client, CancellationToken ct)
        {
            _client = client;
            _ct = ct;
            _registration = ct.Register(() =>
            {
                _ = OnOwnThread(_driver.Cancel);
                _ = Task.Delay(Patience, CancellationToken.None).ContinueWith(_ => _patienceIsOver.TrySetResult(), TaskScheduler.Default);
            });
        }

        // For the driver's calls that ask the server something.
        public CancellationToken Token => _driver.Token;

        // For the rows of a SELECT that is running. Not Token: when a row is here already, the driver waits for a cancel that is under way
        // before it gives the row, on the thread that asked for it. With a silent server that takes as long as a connection may (tried).
        public CancellationTokenRegistration CancelOnStop(MySqlCommand command) => _ct.Register(() => _ = OnOwnThread(command.Cancel));

        // The end of a call of the driver.
        public async ValueTask<T> WaitAsync<T>(Task<T> call)
        {
            // Most rows are here already.
            if (!call.IsCompleted && await Task.WhenAny(call, _patienceIsOver.Task) != call)
            {
                _client.DisposeAfter(call);
                throw new OperationCanceledException(_ct);
            }
            return await call;
        }

        // Not a thread of the pool: a cancel holds its thread until the second connection is there, or for 10 seconds when nothing answers.
        internal static Task OnOwnThread(Action cancel) => Task.Factory.StartNew(cancel, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        // From now on no stop comes any more. One that is under way can't hit a later statement: the driver's call that it is for ends only
        // after it. _driver needs no disposing, because nothing asks for its wait handle.
        public ValueTask DisposeAsync() => _registration.DisposeAsync();
    }
}
