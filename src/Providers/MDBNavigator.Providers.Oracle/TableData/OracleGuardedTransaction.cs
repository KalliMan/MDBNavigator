using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using System.Data;

namespace MDBNavigator.Providers.Oracle
{
    // One transaction for statements of the app's own on a user's tables, with a time limit that holds also when the server doesn't obey: a change that waits for
    // another session can't be stopped by the driver, and would be saved later if the driver committed by itself (spec, "What was tried"). So
    // the driver never commits, and a statement that doesn't end in time is given up with its connection (OracleRunningStatement), on which nothing is ever
    // committed.
    internal sealed class OracleGuardedTransaction
    {
        // After a statement's time limit or a Stop: so long it may take to end, and so long the rollback. With the editor's own limit they must stay below the
        // browser's 60 seconds.
        private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan RollbackWait = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan CommitWait = TimeSpan.FromSeconds(10);

        private readonly OracleConnection _connection;
        private readonly OracleConnections _connections;
        private readonly OracleSession _session;
        private bool _discard;

        internal OracleGuardedTransaction(OracleConnection connection, OracleConnections connections, OracleSession session)
        {
            _connection = connection;
            _connections = connections;
            _session = session;
        }

        // Set when something on the connection didn't end: over when the connection may be closed. Null: now.
        internal Task? StillBusy { get; private set; }

        // A statement that returns no rows. Returns the rows it changed.
        internal Task<int> ChangeAsync(string sql, IEnumerable<OracleParameter> parameters, int limitSeconds, CancellationToken ct)
            => RunAsync(Command(sql, parameters), OracleStatementKind.Change, (_, reader) => reader.RecordsAffected, limitSeconds, ct);

        internal Task<T> QueryAsync<T>(OracleCommand command, Func<OracleRunningStatement, OracleDataReader, T> read, int limitSeconds, CancellationToken ct)
            => RunAsync(command, OracleStatementKind.Query, read, limitSeconds, ct);

        internal OracleCommand Command(string sql, IEnumerable<OracleParameter> parameters)
        {
            var command = new OracleCommand(sql, _connection) { BindByName = true };
            command.Parameters.AddRange(parameters.ToArray());
            return command;
        }

        // Throws TimeoutException when the time was up, whether the statement ended then or was given up; an OperationCanceledException after a Stop.
        private async Task<T> RunAsync<T>(OracleCommand command, OracleStatementKind kind, Func<OracleRunningStatement, OracleDataReader, T> read, int limitSeconds, CancellationToken ct)
        {
            _connection.AutoCommit = false;
            T result;
            await using var running = new OracleRunningStatement(command, new OracleStatement(command.CommandText, 1, 0, kind),
                over => OracleSessionCancel.RunAsync(_connections, _session, over), limitSeconds, ct, GiveUpAfter);
            try
            {
                var reader = await running.ExecuteAsync();
                result = await running.RunAsync(() => Task.FromResult(read(running, reader)));
                // From here on no limit and no Stop can begin for it.
                await running.DisposeAsync();
                if (running.IsStopping)
                {
                    // One came in the moment in which the statement ended.
                    throw new TimeoutException();
                }
                return result;
            }
            catch (Exception ex) when (running.IsStopping)
            {
                // A CANCEL SQL can still be on its way, and would hit what the pool's next user runs.
                _discard = true;
                if (running.LeftBehind is { } leftBehind)
                {
                    StillBusy = FinishAsync(leftBehind);
                }
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException(null, ex);
            }
            catch (Exception ex)
            {
                throw OracleErrors.Of(ex, _connection, null, _session.Charset);
            }
        }

        // What a commit can be refused with, after which the server has rolled everything back: a constraint that is checked only now, or a materialized view that
        // is refreshed with it.
        private static readonly int[] Refusals = [2091, 12008, 12048];

        // Never cancelled: nobody would know then whether it happened. Throws NotConfirmedException when nobody knows, which is any error but those above: with a
        // database link, for example, the transaction can be in doubt. Any other exception is the server's refusal.
        internal async Task CommitAsync()
        {
            var saving = Task.Run(_connection.Commit);
            if (await Task.WhenAny(saving, Task.Delay(CommitWait)) != saving)
            {
                StillBusy = FinishAsync(saving);
                throw new NotConfirmedException();
            }
            try
            {
                await saving;
            }
            catch (Exception ex) when (ex is not OracleException { Number: var number } || !Refusals.Contains(number))
            {
                throw new NotConfirmedException();
            }
            catch (Exception ex)
            {
                throw OracleErrors.Of(ex, _connection, null, _session.Charset);
            }
        }

        internal sealed class NotConfirmedException : Exception;

        // Rolls back what is open. Never throws, and nothing is open afterwards on a connection that goes on. discard: the pool must not keep the connection, because
        // what ran on it can have changed its session.
        internal async Task EndAsync(bool discard = false)
        {
            if (StillBusy is not null)
            {
                return;
            }
            var end = Task.Run(() => RollBack(_connection, discard || _discard));
            if (await Task.WhenAny(end, Task.Delay(RollbackWait)) != end)
            {
                StillBusy = end;
            }
        }

        private async Task FinishAsync(Task leftBehind)
        {
            try
            {
                await leftBehind;
            }
            catch (Exception)
            {
                // Nobody waits for it any more.
            }
            RollBack(_connection, discard: true);
        }

        // Never throws. Twice, because a Cancel that came too late for its statement can hit the first one. discard: makes the pool close the connection instead of
        // keeping it, which also happens when the rollback fails.
        internal static void RollBack(OracleConnection connection, bool discard)
        {
            var isOver = false;
            for (var attempt = 0; attempt < 2 && !isOver; attempt++)
            {
                try
                {
                    if (connection.State == ConnectionState.Open && connection.IsInTransaction)
                    {
                        connection.Rollback();
                    }
                    isOver = true;
                }
                catch (Exception)
                {
                    // Closing it without a commit undoes the changes too.
                }
            }
            if (!discard && isOver)
            {
                return;
            }
            try
            {
                OracleConnection.ClearPool(connection);
            }
            catch (Exception)
            {
                // It is lost, and the pool doesn't keep it either.
            }
        }
    }
}
