using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using System.Data;

namespace MDBNavigator.Providers.Oracle
{
    // One statement of a script on the server, from sending it to closing its last result. Every call of the driver goes through
    // RunAsync, on a thread of its own, so that Stop and the time limit end the wait even when the server doesn't obey:
    // - The driver's Cancel, at once and then again and again: one that comes before the statement is on its way does nothing. Never for an array of rows: in the
    //   middle of one the driver takes the answer for a lost connection and closes it, and the rows that were in are saved (tried).
    // - After 1.5 seconds ALTER SYSTEM CANCEL SQL over a second connection, for users who may (OracleSessionCancel). It is what ends an
    //   update that waits for a locked row; the driver's Cancel doesn't (tried).
    // - After 10 seconds the connection is given up. The driver can't close it before the server is done, so what is left is done in
    //   the background (OracleQueryRunner.StillBusy), and nothing is ever committed there.
    // The driver never gets the run's token, nor its own time limit: that one ends with the same error as Stop, and doesn't end a wait
    // for a locked row either.
    internal sealed class OracleRunningStatement : IAsyncDisposable
    {
        private static readonly TimeSpan Again = TimeSpan.FromMilliseconds(200);
        private static readonly TimeSpan CancelSqlAfter = TimeSpan.FromMilliseconds(1500);
        private static readonly TimeSpan CancelSqlGrace = TimeSpan.FromSeconds(1);
        internal static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(10);

        private const string GaveUp = "The server didn't stop the statement within 10 seconds, so its connection was given up. ";

        private readonly OracleCommand _command;
        private readonly OracleStatement _statement;
        private readonly Func<CancellationToken, Task> _cancelSql;
        private readonly CancellationToken _ct;
        private readonly int _limitSeconds;
        private readonly TimeSpan _giveUpAfter;
        private readonly CancellationTokenRegistration _registration;
        private readonly Timer? _limit;
        private readonly CancellationTokenSource _over = new();
        private readonly TaskCompletionSource _giveUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Lock _lock = new();
        private Task? _stopping;
        private Task? _leftBehind;
        private OracleDataReader? _reader;
        private bool _disposed;

        // cancelSql: OracleSessionCancel's. limitSeconds: for the whole statement with its rows; 0: none. giveUpAfter: another time than GiveUpAfter,
        // for a caller with words of its own (OracleGuardedTransaction).
        internal OracleRunningStatement(OracleCommand command, OracleStatement statement, Func<CancellationToken, Task> cancelSql, int limitSeconds, CancellationToken ct,
            TimeSpan? giveUpAfter = null)
        {
            _giveUpAfter = giveUpAfter ?? GiveUpAfter;
            _command = command;
            _statement = statement;
            _cancelSql = cancelSql;
            _limitSeconds = limitSeconds;
            _ct = ct;
            if (limitSeconds > 0)
            {
                _limit = new Timer(_ => Stop(), null, TimeSpan.FromSeconds(limitSeconds), Timeout.InfiniteTimeSpan);
            }
            _registration = ct.Register(Stop);
        }

        internal OracleStatement Statement => _statement;

        internal OracleStatementKind Kind => _statement.Kind;

        internal bool IsStopping { get { lock (_lock) { return _stopping is not null; } } }

        // Ends when the server is done with a statement that was given up. Null: it wasn't.
        internal Task? LeftBehind => _leftBehind;

        internal async Task<OracleDataReader> ExecuteAsync()
        {
            _reader = await RunAsync(() => _command.ExecuteReaderAsync(CancellationToken.None), isSaved: Kind == OracleStatementKind.Other);
            return _reader;
        }

        // The columns of a query, without running it. Called inside RunAsync.
        internal OracleDataReader Describe() => _command.ExecuteReader(CommandBehavior.SchemaOnly);

        // isSaved: a call that ended well counts, also when Stop came meanwhile, because it can't be undone.
        internal async Task<T> RunAsync<T>(Func<Task<T>> call, bool isSaved = false)
        {
            if (IsStopping)
            {
                throw Stopped(null);
            }
            var running = Task.Run(call);
            if (!running.IsCompleted && await Task.WhenAny(running, _giveUp.Task) != running)
            {
                _leftBehind = FinishLaterAsync(running);
                throw new ChangesKeptException(GaveUp + Kind switch
                {
                    OracleStatementKind.Block => "The block may still be running in the server. Its changes won't be saved, except those that it commits itself.",
                    OracleStatementKind.Other => "The statement may still be waiting or running in the server, and if it ends there, what it changes stays.",
                    _ => "The statement may still be waiting or running in the server, but its changes won't be saved."
                    // After the time limit nobody pressed Stop, so the message must say what ended it.
                }, _ct.IsCancellationRequested ? null : Stopped(null));
            }
            try
            {
                var result = await running;
                if (!IsStopping || isSaved)
                {
                    return result;
                }
                // The reader of a statement that ended just then.
                (result as IDisposable)?.Dispose();
            }
            catch (Exception ex) when (IsStopping)
            {
                // Whatever the driver answered: the app's own token says why it ended, because the driver has one error for all of it.
                throw Stopped(ex);
            }
            throw Stopped(null);
        }

        private Exception Stopped(Exception? inner) => _ct.IsCancellationRequested
            ? new OperationCanceledException("The run was stopped.", inner, _ct)
            : new OracleDatabaseException($"The statement was stopped after {_limitSeconds} seconds, this server's time limit for one statement.", OracleErrors.Cancelled);

        private void Stop()
        {
            lock (_lock)
            {
                if (!_disposed)
                {
                    _stopping ??= Task.WhenAll(Task.Run(CancelUntilOverAsync), Task.Run(CancelSqlLaterAsync), Task.Run(GiveUpLaterAsync));
                }
            }
        }

        private async Task CancelUntilOverAsync()
        {
            if (_command.ArrayBindCount > 0)
            {
                return;
            }
            while (!_over.IsCancellationRequested && !_giveUp.Task.IsCompleted)
            {
                try
                {
                    _command.Cancel();
                }
                catch (Exception)
                {
                    // The statement is over or the connection is gone.
                }
                await WaitAsync(Again);
            }
        }

        private async Task CancelSqlLaterAsync()
        {
            await WaitAsync(CancelSqlAfter);
            if (!_over.IsCancellationRequested)
            {
                // The driver can hang on the second connection too, whatever its token says. The run doesn't wait for that.
                var cancelling = Task.Run(() => _cancelSql(_over.Token));
                await Task.WhenAny(cancelling, Task.Delay(Timeout.InfiniteTimeSpan, _over.Token));
                await Task.WhenAny(cancelling, Task.Delay(CancelSqlGrace));
                // Not allowed, or no second connection to be had: then only the driver's Cancel is left.
                _ = cancelling.ContinueWith(done => _ = done.Exception, TaskScheduler.Default);
            }
        }

        private async Task GiveUpLaterAsync()
        {
            await WaitAsync(_giveUpAfter);
            if (!_over.IsCancellationRequested)
            {
                _giveUp.TrySetResult();
            }
        }

        private async Task WaitAsync(TimeSpan time)
            => await Task.Delay(time, _over.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        private async Task FinishLaterAsync<T>(Task<T> running)
        {
            try
            {
                (await running as IDisposable)?.Dispose();
                _reader?.Dispose();
            }
            catch (Exception)
            {
                // Nobody waits for this statement any more.
            }
            try
            {
                _command.Dispose();
            }
            catch (Exception)
            {
                // Same.
            }
        }

        // Closes the result; the rows that weren't read stay in the server, which is quick.
        public async ValueTask DisposeAsync()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
            }
            await _registration.DisposeAsync();
            if (_limit is not null)
            {
                await _limit.DisposeAsync();
            }
            await _over.CancelAsync();
            // No Cancel may come after this: it would hit what runs next. (A CANCEL SQL on its way can, but only after a Stop, when nothing
            // but the rollback comes next.)
            await (_stopping ?? Task.CompletedTask);
            // _over isn't disposed: a CANCEL SQL that nobody waits for any more may still ask its token.
            if (_leftBehind is null)
            {
                try
                {
                    _reader?.Dispose();
                    _command.Dispose();
                }
                catch (Exception)
                {
                    // On a connection that is lost. What brought us here must not be replaced.
                }
            }
        }
    }
}
