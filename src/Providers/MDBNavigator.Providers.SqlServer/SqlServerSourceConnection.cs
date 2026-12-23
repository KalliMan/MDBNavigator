using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.SqlClient;
using System.Data;

namespace MDBNavigator.Providers.SqlServer
{
    // The connection that a table is read from on its way to another database type. Everything goes through SqlClient's synchronous
    // calls, on a thread of its own:
    // - Only those can be stopped while the server keeps sending (SqlServerQueryRunner).
    // - An asynchronous call whose token was cancelled never ends when the server has gone silent, not even at its time limit
    //   (tried). A synchronous one ends then, some seconds after the limit.
    internal sealed class SqlServerSourceConnection
    {
        private readonly SqlConnection _connection;
        private readonly Action<Task> _disposeAfter;
        private bool _hasSnapshot;

        // disposeAfter: keeps the connection open until the task ends (SqlServerClient.DisposeAfter), for work that the server
        // doesn't end in time after a stop.
        public SqlServerSourceConnection(SqlConnection connection, Action<Task> disposeAfter)
        {
            _connection = connection;
            _disposeAfter = disposeAfter;
        }

        public SqlConnection Connection => _connection;

        // What uses the connection, or used it last. Nothing else may before it has ended.
        public Task Work { get; private set; } = Task.CompletedTask;

        // Throws OperationCanceledException soon after ct is cancelled, whether the server answers or not. work: ends by itself some
        // time after ct is cancelled.
        public async Task<T> RunAsync<T>(Func<T> work, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var running = Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
            Work = running;
            var givenUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using (ct.Register(() => _ = GiveUpLaterAsync(givenUp)))
            {
                if (await Task.WhenAny(running, givenUp.Task) != running)
                {
                    _disposeAfter(running);
                    throw Stopped(null, ct);
                }
            }
            try
            {
                return await running;
            }
            // Whatever comes after a stop comes from it.
            catch (Exception ex) when (ct.IsCancellationRequested)
            {
                throw Stopped(ex, ct);
            }
        }

        private static async Task GiveUpLaterAsync(TaskCompletionSource givenUp)
        {
            await Task.Delay(SqlServerCopyState.Patience);
            givenUp.TrySetResult();
        }

        private static OperationCanceledException Stopped(Exception? inner, CancellationToken ct) => new("The copy was stopped.", inner, ct);

        // One command with the connection's time limit (30 seconds). names: its parameters.
        public Task<T> QueryAsync<T>(string sql, IReadOnlyList<(string Name, string Value)> names, Func<SqlDataReader, T> read, CancellationToken ct) => RunAsync(() =>
        {
            using var command = new SqlCommand(sql, _connection);
            foreach (var (name, value) in names)
            {
                command.Parameters.Add(name, SqlDbType.NVarChar, 4000).Value = value;
            }
            var stop = new SqlServerStopOnCancel(command, ct);
            try
            {
                using var reader = command.ExecuteReader();
                return read(reader);
            }
            finally
            {
                // This thread is the call's own, so it may wait.
                stop.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }, ct);

        // The rows as they are now, until EndAsync. The snapshot is taken by the first statement that touches a table; reading the
        // catalog doesn't (tried). From then on the server refuses the rows of a table that was changed.
        // column: one that the login may read. TOP (0) 1 would need them all.
        public Task BeginSnapshotAsync(string schema, string table, string column, CancellationToken ct)
        {
            _hasSnapshot = true;
            return QueryAsync("SET TRANSACTION ISOLATION LEVEL SNAPSHOT; BEGIN TRANSACTION; "
                + $"SELECT TOP (0) {SqlServerIdentifier.Quote(column)} FROM {SqlServerIdentifier.Qualified(schema, table)};", [], reader => reader.Read(), ct);
        }

        // Gives the connection back as it was.
        public Task EndAsync() => FinishAsync(EndSnapshotAsync);

        // What has to be done also after an error or a stop. finish: gets the last work, which it has to wait for. The server gets some
        // time for it, but none when it didn't even end the last work.
        public async Task FinishAsync(Func<Task, Task> finish)
        {
            var isFree = Work.IsCompleted;
            Work = finish(Work);
            if (await Task.WhenAny(Work, Task.Delay(isFree ? SqlServerCopyState.Patience : TimeSpan.Zero)) != Work)
            {
                _disposeAfter(Work);
            }
        }

        // There is nothing to save. The pool ends a transaction by itself, but never resets the isolation level: the next request on
        // this connection would have the copy's.
        private async Task EndSnapshotAsync(Task work)
        {
            try
            {
                await work;
            }
            catch (Exception)
            {
                // Told to the user already.
            }
            if (!_hasSnapshot)
            {
                return;
            }
            await Task.Factory.StartNew(() =>
            {
                try
                {
                    using var command = new SqlCommand("IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION; SET TRANSACTION ISOLATION LEVEL READ COMMITTED;", _connection);
                    command.ExecuteNonQuery();
                }
                catch (Exception)
                {
                    SqlConnection.ClearPool(_connection);
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        // Right after the error the connection may still call itself open; an error of class 20 and more ends it.
        public bool IsBroken(Exception ex)
            => ex is SqlException { Class: >= 20 } || (ex is SqlException or InvalidOperationException or IOException && _connection.State != ConnectionState.Open);
    }
}
