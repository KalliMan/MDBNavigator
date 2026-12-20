using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MySqlConnector;
using System.Data;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;

namespace MDBNavigator.Providers.MySql
{
    // Runs a script statement by statement (MySqlScriptSplitter), as PostgresQueryRunner does, and streams every result set a
    // statement returns (a CALL can have several, numbered in the run as SqlServerQueryRunner numbers them). What differs:
    // - The driver never gets the run's token. A RunningStatement stops a statement itself, in stages: KILL QUERY at once, KILL of
    //   the run's session after 1.5 seconds, and after 10 seconds the connection is given up.
    //   The server refuses both commands while the session is inside another user's function, so KILL is repeated until one
    //   lands between two calls. A query that calls such a function usually ends within a few seconds; one that spends nearly
    //   all its time inside it, like another user's procedure, may have to be given up, and so may a run of an account that
    //   can't open a second connection. The driver can't close a connection in the middle of a statement, so it is closed
    //   when the server is done.
    // - At the row limit a statement is stopped only when the app knows that this undoes nothing (MySqlStatementRules).
    // - Every run ends with a reset of its session, and its connection never goes back to the pool (EndSessionAsync).
    // - A row is always read whole: the driver has it in memory before the app can look at it, so maxRowBytes only limits what
    //   is sent.
    // Warnings (onNotice) and an error's place come with 2.10c. StreamPlan with 2.10h.
    internal sealed class MySqlQueryRunner : IQueryRunner
    {
        // Values of this size or less are always read whole: numbers, dates, short text. Only big values are cut.
        private const int SmallValueBytes = 1024;

        // A batch is sent when it has batchSize rows or its values reach this many bytes.
        private const int BatchTargetBytes = 1024 * 1024;

        // What a value other than text and binary counts toward the row's bytes: about what the server sends for most of them.
        private const int FixedValueBytes = 8;

        // After this long a statement that wouldn't stop is left alone, and the run ends (spec, decision 2).
        private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(10);

        // The reset at the end of a run, and the lookup of views at the row limit, give up after this long.
        private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(5);

        internal const string GaveUp = "The server didn't stop the statement within 10 seconds, so its connection was given up. "
            + "The server may go on with the statement, and what it changes may stay.";

        private readonly MySqlConnection _connection;
        private readonly MySqlDataSource _dataSource;
        private readonly MySqlServerInfo _server;

        public MySqlQueryRunner(MySqlConnection connection, MySqlDataSource dataSource, MySqlServerInfo server)
        {
            _connection = connection;
            _dataSource = dataSource;
            _server = server;
        }

        // Set when a statement wouldn't stop: ends when the connection may be disposed. Null: now.
        internal Task? StillBusy { get; private set; }

        public async IAsyncEnumerable<QueryStreamItem> StreamQuery(
            string script,
            int batchSize,
            int? commandTimeoutSeconds = null,
            int? maxRowsPerResultSet = null,
            int? maxRowBytes = null,
            QueryStreamStats? stats = null,
            Action<QueryNotice>? onNotice = null,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            // onNotice isn't called yet: MySQL's warnings (SHOW WARNINGS) come with 2.10c.
            try
            {
                // Before the script is split: its sql_mode decides how to read it.
                var sqlMode = await StartAsync(ct);
                var statements = MySqlScriptSplitter.Split(script, MySqlScriptRules.From(sqlMode, _server.IsMariaDb));
                // Result sets are numbered per run, from 0 and without gaps: a result without columns gets none.
                var nextResultSetIndex = 0;
                // Whether every statement so far is of a kind that can't change how a later one is read (KeepsSession).
                var sessionKept = true;

                for (var index = 0; index < statements.Count; index++)
                {
                    // A run stopped between two statements doesn't start the next one. Checked only here, where no reader is open.
                    ct.ThrowIfCancellationRequested();

                    var statement = statements[index];
                    yield return new StatementStarted { StatementIndex = index, StatementCount = statements.Count, Line = statement.Line, Offset = statement.Offset };

                    var statementClock = Stopwatch.StartNew();
                    long statementRows = 0;
                    var resultSetCount = 0;
                    var stoppedAtLimit = false;

                    var command = new MySqlCommand(statement.Text, _connection);
                    if (commandTimeoutSeconds.HasValue)
                    {
                        command.CommandTimeout = commandTimeoutSeconds.Value;
                    }
                    await using var running = new RunningStatement(this, command, ct);
                    var reader = await OrLostAsync(running.ExecuteAsync());
                    do
                    {
                        // A statement without columns (INSERT, SET) has no result set. Its count comes below.
                        if (reader.FieldCount == 0)
                        {
                            continue;
                        }

                        var types = reader.GetColumnSchema().Select(column => ((MySqlDbColumn)column).ProviderType).ToArray();
                        var columns = new ColumnInfo[types.Length];
                        for (var i = 0; i < types.Length; i++)
                        {
                            columns[i] = new ColumnInfo(reader.GetName(i), MySqlCellValue.CategoryOf(reader.GetFieldType(i), types[i]), MySqlCellValue.TypeName(types[i]));
                        }

                        var resultSetIndex = nextResultSetIndex++;
                        resultSetCount++;
                        var batchRows = new List<object?[]>(batchSize);
                        long batchBytes = 0;
                        var batchIndex = 0;
                        long resultRows = 0;
                        var limitReached = false;

                        while (await OrLostAsync(running.ReadAsync()))
                        {
                            // The driver has the whole row in memory already, so a synchronous read doesn't wait for the network.
                            var (row, rowBytes) = ReadRow(reader, types, columns, maxRowBytes);
                            batchRows.Add(row);
                            batchBytes += rowBytes;
                            resultRows++;
                            statementRows++;
                            if (stats != null) stats.RowCount++;

                            if (maxRowsPerResultSet.HasValue && resultRows >= maxRowsPerResultSet.Value)
                            {
                                // One more row is read only to learn whether the result is longer; it is not sent.
                                // A result of exactly the limit is complete, not truncated.
                                limitReached = await OrLostAsync(running.ReadAsync());
                                break;
                            }

                            if (batchRows.Count == batchSize || batchBytes >= BatchTargetBytes)
                            {
                                yield return new QueryBatch
                                {
                                    StatementIndex = index,
                                    ResultSetIndex = resultSetIndex,
                                    IsFirstBatch = batchIndex == 0,
                                    IsLastBatch = false,
                                    BatchIndex = batchIndex,
                                    Columns = batchIndex == 0 ? columns : null,
                                    Rows = batchRows.ToArray()
                                };
                                batchIndex++;
                                batchRows.Clear();
                                batchBytes = 0;
                            }
                        }

                        // Decided before the last batch goes out, because the batch says whether the rest is being read.
                        var stop = limitReached
                            && sessionKept
                            && MySqlStatementRules.MayBeStopped(statement)
                            && await ChangesNothingAsync(statement, isFirst: index == 0);

                        // Yielded before the stop or the skipping starts, so the browser has the rows and its tab while the server
                        // is still busy.
                        yield return new QueryBatch
                        {
                            StatementIndex = index,
                            ResultSetIndex = resultSetIndex,
                            IsFirstBatch = batchIndex == 0,
                            IsLastBatch = true,
                            BatchIndex = batchIndex,
                            Columns = batchIndex == 0 ? columns : null,
                            Rows = batchRows.ToArray(),
                            Truncated = limitReached,
                            SkippingRest = limitReached && !stop
                        };

                        if (limitReached)
                        {
                            if (stats != null) stats.Truncated = true;
                            if (stop)
                            {
                                await OrLostAsync(running.StopAtLimitAsync());
                                stoppedAtLimit = true;
                                break;
                            }
                            // The user's Stop still ends this: ReadAsync notices the token.
                            while (await OrLostAsync(running.ReadAsync()))
                            {
                            }
                        }
                    }
                    while (await OrLostAsync(running.NextResultAsync()));

                    // The count is known once the reader is past the statement. A statement that was stopped has none.
                    var recordsAffected = stoppedAtLimit ? -1 : MySqlStatementRules.RecordsAffected(statement, running.RecordsAffected);
                    if (stats != null && recordsAffected >= 0)
                    {
                        // As a long: many statements of int.MaxValue rows (the driver's own cap) must not turn the total negative.
                        stats.RecordsAffected = (int)Math.Min((long)Math.Max(stats.RecordsAffected, 0) + recordsAffected, int.MaxValue);
                    }

                    // Closed here, not at the end of the loop body, so the clock includes the reader's close. Disposing twice is fine.
                    await running.DisposeAsync();
                    statementClock.Stop();
                    sessionKept &= MySqlStatementRules.KeepsSession(statement);
                    yield return new StatementFinished
                    {
                        StatementIndex = index,
                        Line = statement.Line,
                        Offset = statement.Offset,
                        RowCount = statementRows,
                        ResultSetCount = resultSetCount,
                        RecordsAffected = recordsAffected,
                        ElapsedMs = statementClock.ElapsedMilliseconds
                    };
                }
            }
            finally
            {
                // A statement that was given up still runs on this connection: FinishLaterAsync ends the session when it is done.
                if (StillBusy is null)
                {
                    await EndSessionAsync();
                }
            }
        }

        public IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null,
            CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MySQL, DatabaseFeature.Plan);

        // A broken connection is an expected failure of the run, not a fault of the app (MySqlConnectionLostException). Placed
        // around the calls on a RunningStatement, not inside it: that class only knows Stop. A stop comes first: WaitAsync has
        // turned whatever the driver threw into OperationCanceledException when the run's token was cancelled. A call that
        // is done already costs no state machine.
        private static ValueTask<T> OrLostAsync<T>(Task<T> call)
            => call.IsCompletedSuccessfully ? new ValueTask<T>(call.Result) : AwaitOrLostAsync(call);

        private static ValueTask OrLostAsync(Task call)
            => call.IsCompletedSuccessfully ? ValueTask.CompletedTask : new ValueTask(AwaitOrLostAsync(call));

        private static async ValueTask<T> AwaitOrLostAsync<T>(Task<T> call)
        {
            try
            {
                return await call;
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                throw new MySqlConnectionLostException(ex);
            }
        }

        private static async Task AwaitOrLostAsync(Task call)
        {
            try
            {
                await call;
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                throw new MySqlConnectionLostException(ex);
            }
        }

        // One row's values, in column order, as JSON cell values, and the bytes they count for, for the batch's size.
        private static (object?[] Row, long Bytes) ReadRow(MySqlDataReader reader, MySqlDbType[] types, ColumnInfo[] columns, int? maxRowBytes)
        {
            var row = new object?[types.Length];
            long rowBytes = 0;
            for (var i = 0; i < types.Length; i++)
            {
                var value = MySqlCellValue.ReadRaw(reader, i, types[i]);
                // Its size is its text in UTF-8, its bytes, or 8. Binary is measured before it becomes hex text.
                long size = value switch
                {
                    null => 0,
                    string text => Encoding.UTF8.GetByteCount(text),
                    byte[] bytes => bytes.Length,
                    _ => FixedValueBytes
                };

                if (maxRowBytes.HasValue && size > SmallValueBytes && rowBytes + size > maxRowBytes.Value)
                {
                    // Text and JSON keep their beginning, so the user still sees what the value is; anything else gets only its size.
                    var preview = value is string whole && columns[i].Category is DbTypeCategory.Text or DbTypeCategory.Json ? Preview(whole) : null;
                    var cut = CutCellText.For(preview, size);
                    row[i] = cut;
                    rowBytes += cut.Length;
                    continue;
                }

                row[i] = MySqlCellValue.From(value, types[i]);
                rowBytes += size;
            }
            return (row, rowBytes);
        }

        // The beginning of a text, not ending in half of a surrogate pair.
        private static string Preview(string text)
        {
            var length = Math.Min(text.Length, CutCellText.PreviewChars);
            return text[..(length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
        }

        // The run's own session: its number, the client address and port it came from, and its server.
        private sealed record RunSession(long Id, string Host, string Server);

        private const string ServerText = "CONCAT_WS(' ', @@hostname, @@port, @@server_id)";

        // Ten looks in one round trip, up to the first that sees the session: far from the server, one a trip would take too long.
        private static readonly string IsOnRunsServer = "SELECT " + string.Join(" OR ", Enumerable.Repeat(
            $"EXISTS (SELECT 1 FROM information_schema.PROCESSLIST WHERE ID = @id AND HOST = @host AND {ServerText} = @server)", 10));

        // Null when it can't be told. Then nothing is ended with KILL, and nothing is stopped at the row limit.
        private RunSession? _session;

        // Before anything of the script runs: later the connection is busy.
        private async Task<string> StartAsync(CancellationToken ct)
        {
            try
            {
                _session = await ReadSessionAsync(ct);
                // Last, so that no warning about information_schema is left for the script's SHOW WARNINGS.
                return (await ReadRowAsync("SELECT @@sql_mode", reader => reader.GetString(0), ct))!;
            }
            catch (ChangesKeptException)
            {
                // The server didn't answer, but nothing of the script was sent, so there is nothing that could stay.
                throw new OperationCanceledException("The run was stopped.", ct);
            }
        }

        // One row, or null. As a RunningStatement, so Stop works here as everywhere.
        private async Task<T?> ReadRowAsync<T>(string sql, Func<MySqlDataReader, T?> read, CancellationToken ct) where T : class
        {
            await using var statement = new RunningStatement(this, new MySqlCommand(sql, _connection), ct);
            var reader = await statement.ExecuteAsync();
            var row = await statement.ReadAsync() ? read(reader) : null;
            // To the end: a statement disposed before that is stopped.
            await statement.NextResultAsync();
            return row;
        }

        private async Task<RunSession?> ReadSessionAsync(CancellationToken ct)
        {
            try
            {
                // A proxy has numbers of its own, and can give the server's session to somebody else.
                return await ReadRowAsync(
                    $"SELECT ID, HOST, {ServerText} FROM information_schema.PROCESSLIST WHERE ID = CONNECTION_ID()",
                    reader => reader.GetInt64(0) == _connection.ServerThread
                        ? new RunSession(reader.GetInt64(0), reader.GetString(1), reader.GetString(2))
                        : null,
                    ct);
            }
            catch (MySqlException)
            {
                return null;
            }
        }

        // Whether the other connection is on the run's server: only that one has a session with this number and this client
        // port. Several addresses, or one with several servers behind it, can lead a second connection elsewhere. False also
        // while the session is inside another user's function, because the server hides it then.
        private async Task<bool> IsOnRunsServerAsync(MySqlConnection other)
        {
            if (_session is not { } session)
            {
                return false;
            }
            await using var command = new MySqlCommand(IsOnRunsServer, other) { CommandTimeout = 3 };
            command.Parameters.AddWithValue("@id", session.Id);
            command.Parameters.AddWithValue("@host", session.Host);
            command.Parameters.AddWithValue("@server", session.Server);
            return Convert.ToInt64(await command.ExecuteScalarAsync()) == 1;
        }

        // Whether stopping the statement at the row limit changes nothing: none of its names is a view in any database (a view can
        // call a function that writes, and the user may not see either), and, when an earlier statement could have switched a role
        // on, no role is left that a new session hasn't switched on (the second connection wouldn't see what the role opens).
        // Asked over a second connection, because this one is busy, and an extra statement on it would change ROW_COUNT(),
        // FOUND_ROWS() and SHOW WARNINGS for the script. Names are compared without their database, which only costs time.
        // On any error, or after 5 seconds, or when the second connection isn't on the run's server, the answer is no. No log line:
        // the names are the user's.
        private async Task<bool> ChangesNothingAsync(MySqlStatement statement, bool isFirst)
        {
            try
            {
                using var timeout = new CancellationTokenSource(ShortWait);
                await using var connection = await _dataSource.OpenConnectionAsync(timeout.Token);
                if (!await IsOnRunsServerAsync(connection))
                {
                    return false;
                }

                await using var command = connection.CreateCommand();
                command.CommandTimeout = (int)ShortWait.TotalSeconds;
                var parameters = new List<string>();
                foreach (var name in statement.Names)
                {
                    var parameter = "@n" + parameters.Count;
                    command.Parameters.AddWithValue(parameter, name);
                    parameters.Add(parameter);
                }

                var text = $"SELECT EXISTS (SELECT 1 FROM information_schema.TABLES WHERE TABLE_TYPE = 'VIEW' AND TABLE_NAME IN ({string.Join(", ", parameters)}))";
                if (!isFirst)
                {
                    text += " OR EXISTS (SELECT 1 FROM information_schema.APPLICABLE_ROLES WHERE ROLE_NAME NOT IN "
                        + "(SELECT ROLE_NAME FROM information_schema.ENABLED_ROLES WHERE ROLE_NAME IS NOT NULL))";
                }
                command.CommandText = text;
                return Convert.ToInt64(await command.ExecuteScalarAsync(timeout.Token)) == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Ends when the connection may be disposed (StillBusy): the reset gets 5 seconds, and a server that is slower than that
        // is left to finish it in the background.
        private async Task EndSessionAsync()
        {
            var end = ResetAsync();
            if (await Task.WhenAny(end, Task.Delay(ShortWait)) != end)
            {
                StillBusy = end;
            }
        }

        // Ends what a run leaves in its session: an open transaction, locks, temporary tables, variables, autocommit and sql_mode
        // (ResetConnectionAsync, 4 ms), and makes the pool close the connection instead of keeping it. The reset alone isn't
        // enough: a role (SET ROLE) and the database of a USE that the driver didn't hear of (session_track_schema off) survive it,
        // and the next run would have them. Comparing CURRENT_ROLE() and DATABASE() before and after would cover those two, but
        // not the next one a server version adds; a closed connection leaves nothing to check. The driver can only clear the pool
        // as a whole, so idle connections of the same user to the same database are closed too, and opened again when needed.
        // Never throws: the run's outcome is decided already.
        private async Task ResetAsync()
        {
            try
            {
                if (_connection.State == ConnectionState.Open)
                {
                    await _connection.ResetConnectionAsync();
                }
            }
            catch (Exception)
            {
                // The connection is lost or broken: ClearPoolAsync below still makes sure that it isn't reused.
            }
            try
            {
                await MySqlConnection.ClearPoolAsync(_connection);
            }
            catch (Exception)
            {
                // Same.
            }
        }

        // One statement on the server, from sending it to its last result. The driver never gets the run's token: it would
        // cancel on the thread that presses Stop, and nothing would end the wait when the server doesn't obey.
        private sealed class RunningStatement : IAsyncDisposable
        {
            private static readonly TimeSpan Again = TimeSpan.FromMilliseconds(100);
            // The first look for the run's session comes well before the KILL: while it is inside another user's function it isn't seen.
            private static readonly TimeSpan LookAfter = TimeSpan.FromMilliseconds(300);
            private static readonly TimeSpan LookAgain = TimeSpan.FromMilliseconds(5);
            private static readonly TimeSpan KillAfter = TimeSpan.FromMilliseconds(1500);
            // ER_KILL_DENIED_ERROR: "You are not owner of thread …".
            private const int NotOwner = 1095;

            private readonly MySqlQueryRunner _runner;
            private readonly MySqlCommand _command;
            private readonly CancellationToken _ct;
            private readonly CancellationTokenRegistration _registration;
            private readonly CancellationTokenSource _over = new();
            private readonly TaskCompletionSource _giveUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly Lock _lock = new();
            private Task? _cancelling;
            private Task? _givingUp;
            private Task? _killing;
            private MySqlDataReader? _reader;
            // The server has nothing more to send: the last result was read, or the statement failed.
            private bool _ended;
            private bool _disposed;

            public RunningStatement(MySqlQueryRunner runner, MySqlCommand command, CancellationToken ct)
            {
                _runner = runner;
                _command = command;
                _ct = ct;
                _registration = ct.Register(Stop);
            }

            public async Task<MySqlDataReader> ExecuteAsync()
                => _reader = await WaitAsync(_command.ExecuteReaderAsync(CancellationToken.None));

            public Task<bool> ReadAsync() => WaitAsync(_reader!.ReadAsync(CancellationToken.None));

            public async Task<bool> NextResultAsync()
            {
                var more = await WaitAsync(_reader!.NextResultAsync(CancellationToken.None));
                _ended = !more;
                return more;
            }

            // The row limit: the same KILL QUERY as Stop, but the run goes on, so its session isn't ended and nothing is given up:
            // a server that doesn't obey is read to the end.
            public async Task StopAtLimitAsync()
            {
                Cancel();
                try
                {
                    while (await ReadAsync() || await NextResultAsync())
                    {
                    }
                }
                catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.QueryInterrupted)
                {
                }
                _ended = true;
            }

            private async Task<T> WaitAsync<T>(Task<T> call)
            {
                try
                {
                    var result = await OrGiveUpAsync(call);
                    if (!_ct.IsCancellationRequested)
                    {
                        return result;
                    }
                    if (result is MySqlDataReader reader)
                    {
                        _reader = reader;
                    }
                    await CloseReaderAsync();
                }
                catch (Exception ex) when (ex is not ChangesKeptException)
                {
                    _ended = true;
                    if (!_ct.IsCancellationRequested)
                    {
                        throw;
                    }
                }
                // Whatever the driver answered: a stopped SLEEP() returns 1 and fails nothing.
                throw new OperationCanceledException("The run was stopped.", _ct);
            }

            private async Task<T> OrGiveUpAsync<T>(Task<T> call)
            {
                if (!call.IsCompleted && await Task.WhenAny(call, _giveUp.Task) != call)
                {
                    _runner.StillBusy = FinishLaterAsync(call);
                    throw new ChangesKeptException(GaveUp, null);
                }
                return await call;
            }

            // Disposing a reader reads everything that is left; nothing is, once the server has stopped.
            private async Task CloseReaderAsync()
            {
                if (_reader is { IsClosed: false } reader)
                {
                    await OrGiveUpAsync(CloseAsync(reader));
                }
            }

            private static async Task<bool> CloseAsync(MySqlDataReader reader)
            {
                await reader.DisposeAsync();
                return true;
            }

            private void Cancel()
            {
                lock (_lock)
                {
                    _cancelling ??= Task.Run(CancelUntilOverAsync);
                }
            }

            private void Stop()
            {
                Cancel();
                lock (_lock)
                {
                    _givingUp ??= GiveUpLaterAsync();
                    _killing ??= KillSessionLaterAsync();
                }
            }

            private async Task GiveUpLaterAsync()
            {
                await Task.Delay(GiveUpAfter, _over.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (!_over.IsCancellationRequested)
                {
                    _giveUp.TrySetResult();
                }
            }

            // For a statement that KILL QUERY didn't end: ends the run's whole session. The server refuses that too while the
            // session is inside another user's function, hence the quick repeats: between two calls it gets through.
            private async Task KillSessionLaterAsync()
            {
                var clock = Stopwatch.StartNew();
                var over = _over.Token;
                await Task.Delay(LookAfter, over).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                MySqlConnection? other = null;
                var sure = false;
                while (!over.IsCancellationRequested)
                {
                    var wait = LookAgain;
                    try
                    {
                        if (other is not { State: ConnectionState.Open })
                        {
                            // A new connection can be on another server than the last one.
                            sure = false;
                            await CloseAsync(other);
                            other = null;
                            other = await _runner._dataSource.OpenConnectionAsync(over);
                        }
                        sure = sure || await _runner.IsOnRunsServerAsync(other);
                        if (sure && clock.Elapsed >= KillAfter && !over.IsCancellationRequested && await KillAsync(other))
                        {
                            break;
                        }
                    }
                    catch (Exception)
                    {
                        // A busy server, a lost connection, or none to be had: try again until the statement is over or given up.
                        wait = Again;
                    }
                    await Task.Delay(wait, over).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
                await CloseAsync(other);
            }

            private static async Task CloseAsync(MySqlConnection? connection)
            {
                try
                {
                    await (connection?.DisposeAsync() ?? ValueTask.CompletedTask);
                }
                catch (Exception)
                {
                    // It is lost, and nobody needs it any more.
                }
            }

            private async Task<bool> KillAsync(MySqlConnection other)
            {
                try
                {
                    await using var kill = new MySqlCommand($"KILL {_runner._session!.Id}", other) { CommandTimeout = 3 };
                    await kill.ExecuteNonQueryAsync();
                    return true;
                }
                catch (MySqlException ex) when (ex.Number == NotOwner)
                {
                    return false;
                }
            }

            private async Task CancelUntilOverAsync()
            {
                while (!_over.IsCancellationRequested)
                {
                    try
                    {
                        // Does nothing before the statement is on its way, hence the loop, nor after a KILL QUERY that worked.
                        _command.Cancel();
                    }
                    catch (Exception)
                    {
                        // The statement is over or the connection is gone.
                    }
                    await Task.Delay(Again, _over.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }

            private async Task FinishLaterAsync<T>(Task<T> call)
            {
                try
                {
                    if (await call is MySqlDataReader reader)
                    {
                        _reader = reader;
                    }
                    if (_reader is not null)
                    {
                        await _reader.DisposeAsync();
                    }
                }
                catch (Exception)
                {
                    // Nobody is waiting for this statement any more.
                }
                await _command.DisposeAsync();
                await _runner.ResetAsync();
            }

            public async ValueTask DisposeAsync()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                if (_runner.StillBusy is null && !_ended && _reader is not null)
                {
                    // The caller left in the middle of a result.
                    Stop();
                    try
                    {
                        await CloseReaderAsync();
                    }
                    catch (Exception)
                    {
                        // The exception that brought us here must not be replaced.
                    }
                }
                await _registration.DisposeAsync();
                await _over.CancelAsync();
                // No KILL QUERY may come after this: it would hit what runs next.
                await (_cancelling ?? Task.CompletedTask);
                await (_givingUp ?? Task.CompletedTask);
                // _killing isn't waited for: a late KILL can only end this run's own session, which nobody uses after a stopped run.
                _over.Dispose();
                if (_runner.StillBusy is null)
                {
                    if (_reader is not null)
                    {
                        await _reader.DisposeAsync();
                    }
                    await _command.DisposeAsync();
                }
            }

            // checked((int)) in the driver.
            public int RecordsAffected
            {
                get
                {
                    try
                    {
                        return _reader!.RecordsAffected;
                    }
                    catch (OverflowException)
                    {
                        return int.MaxValue;
                    }
                }
            }
        }
    }
}
