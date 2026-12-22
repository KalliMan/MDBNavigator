using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MySqlConnector;
using System.Data;
using System.Diagnostics;
using System.Globalization;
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
    // - Warnings (onNotice) have to be asked for after each statement (Warnings).
    // - StreamPlan sends one EXPLAIN (MySqlExplain) inside a transaction, through the same RunningStatement, so Stop, the time
    //   limit and giving up work as for a script, and the run ends with the same reset, which also ends that transaction.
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

        // The same for a plan read in a read-only transaction (MySqlExplain), where no table can change.
        internal const string GaveUpReadOnly = "The server didn't stop the statement within 10 seconds, so its connection was given up. "
            + "The server may go on with it for a while. It runs in a read-only transaction, so it changes no table.";

        private readonly MySqlConnection _connection;
        private readonly MySqlDataSource _dataSource;
        private readonly MySqlServerInfo _server;
        // The session's own sql_select_limit, which MySqlClient took away for the app's reads. Null: it didn't.
        private readonly ulong? _selectLimit;

        public MySqlQueryRunner(MySqlConnection connection, MySqlDataSource dataSource, MySqlServerInfo server, ulong? selectLimit = null)
        {
            _selectLimit = selectLimit;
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

            var warnings = onNotice is null ? null : new Warnings(this, onNotice, ct);
            try
            {
                // Before the script is split: its sql_mode decides how to read it.
                var (sqlMode, maxAllowedPacket) = await StartAsync(ct);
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

                    // Lost while the last statement's warnings were asked for: that one was over, so it is this one that can't run.
                    if (_connection.State != ConnectionState.Open)
                    {
                        throw new MySqlConnectionLostException(null);
                    }

                    // Never sent (TooLarge). Nothing ran, so there are no warnings to ask for.
                    if (TooLarge(statement.Text, statement, maxAllowedPacket) is { } tooLarge)
                    {
                        throw tooLarge;
                    }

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
                    _current = new Current(index, statement, running, warnings);
                    var reader = await OrFailedAsync(running.ExecuteAsync());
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

                        while (await OrFailedAsync(running.ReadAsync()))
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
                                limitReached = await OrFailedAsync(running.ReadAsync());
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
                                await OrFailedAsync(running.StopAtLimitAsync());
                                stoppedAtLimit = true;
                                break;
                            }
                            // The user's Stop still ends this: ReadAsync notices the token.
                            while (await OrFailedAsync(running.ReadAsync()))
                            {
                            }
                        }
                    }
                    while (await OrFailedAsync(running.NextResultAsync()));

                    // The count is known once the reader is past the statement. A statement that was stopped has none.
                    var recordsAffected = stoppedAtLimit ? -1 : MySqlStatementRules.RecordsAffected(statement, running.RecordsAffected);
                    if (stats != null && recordsAffected >= 0)
                    {
                        // As a long: many statements of int.MaxValue rows (the driver's own cap) must not turn the total negative.
                        stats.RecordsAffected = (int)Math.Min((long)Math.Max(stats.RecordsAffected, 0) + recordsAffected, int.MaxValue);
                    }

                    // Before the warnings are asked for: that isn't the statement's time. Its reader is at the end, so closing it takes none.
                    statementClock.Stop();
                    if (warnings is not null)
                    {
                        await warnings.AfterAsync(_current, resultSetCount > 0, stoppedAtLimit, index + 1 < statements.Count ? statements[index + 1] : null);
                    }
                    // Closed here, not at the end of the loop body. Disposing twice is fine.
                    await running.DisposeAsync();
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

        // The plan of one statement (MySqlExplain). The script is checked once the session's sql_mode is known (StartAsync), which
        // decides how it is read: a script that can't be explained costs that one round trip. The transaction the plan is read in
        // is ended by the reset at the end of the run (EndSessionAsync), whatever happened.
        public async IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var (sqlMode, maxAllowedPacket) = await StartAsync(ct);
                var request = MySqlExplain.Check(MySqlScriptSplitter.Split(script, MySqlScriptRules.From(sqlMode, _server.IsMariaDb)), analyze, _server);
                yield return new StatementStarted
                {
                    StatementIndex = 0,
                    StatementCount = 1,
                    Line = request.Statement.Line,
                    Offset = request.Statement.Offset
                };
                // Never sent (TooLarge), and checked before the setup is: nothing has run.
                if (TooLarge(request.Text, request.Statement, maxAllowedPacket) is { } tooLarge)
                {
                    throw tooLarge;
                }

                var plan = await ReadPlanAsync(request, commandTimeoutSeconds, maxRowBytes, ct);
                yield return new QueryBatch
                {
                    StatementIndex = 0,
                    ResultSetIndex = 0,
                    IsFirstBatch = true,
                    IsLastBatch = true,
                    BatchIndex = 0,
                    // The type name tells the UI which plan format this is.
                    Columns = [new ColumnInfo("QUERY PLAN", DbTypeCategory.Json, _server.PlanFormat)],
                    Rows = [[plan]]
                };
            }
            finally
            {
                // As in StreamQuery: a statement that was given up still runs, and FinishLaterAsync resets the session when it is done.
                if (StillBusy is null)
                {
                    await EndSessionAsync();
                }
            }
        }

        private async Task<string> ReadPlanAsync(MySqlExplain.Request request, int? commandTimeoutSeconds, int? maxRowBytes, CancellationToken ct)
        {
            try
            {
                await ExecuteOwnAsync(request.Setup, commandTimeoutSeconds, ct);
            }
            catch (ChangesKeptException)
            {
                // The server didn't answer, but nothing of the user's was sent, so there is nothing that could stay.
                throw new OperationCanceledException("The run was stopped.", ct);
            }

            var command = new MySqlCommand(request.Text, _connection);
            if (commandTimeoutSeconds.HasValue)
            {
                command.CommandTimeout = commandTimeoutSeconds.Value;
            }
            await using var running = new RunningStatement(this, command, ct, request.ReadOnly ? GaveUpReadOnly : GaveUp);
            _current = new Current(0, request.Statement, running, null, request.ReadOnly);
            var reader = await OrFailedAsync(running.ExecuteAsync());
            var plan = await OrFailedAsync(running.ReadAsync()) && !reader.IsDBNull(0) ? reader.GetString(0) : null;
            // To the end: a statement disposed before that is stopped.
            while (await OrFailedAsync(running.NextResultAsync()))
            {
            }
            await running.DisposeAsync();

            if (plan is null)
            {
                throw new InvalidOperationException("EXPLAIN returned no plan.");
            }
            // Refused rather than cut: a cut JSON can't be read. The driver has it in memory already (see ReadRow).
            var size = Encoding.UTF8.GetByteCount(plan);
            if (maxRowBytes.HasValue && size > maxRowBytes.Value)
            {
                throw new InvalidScriptException(
                    $"The plan is {CutCellText.Size(size)}, more than this server's limit of {CutCellText.Size(maxRowBytes.Value)} per row (QueryExecution:MaxRowBytes).");
            }
            if (!_server.IsMariaDb && MySqlExplain.HasNoPlan(plan))
            {
                throw new InvalidScriptException(MySqlExplain.NoIteratorPlanMessage);
            }
            return plan;
        }

        // Statements of the app's own (the plan's setup), read to their end, through a RunningStatement so Stop works. Their errors
        // aren't the script's, so they stay the driver's.
        private async Task ExecuteOwnAsync(string sql, int? commandTimeoutSeconds, CancellationToken ct)
        {
            var command = new MySqlCommand(sql, _connection);
            if (commandTimeoutSeconds.HasValue)
            {
                command.CommandTimeout = commandTimeoutSeconds.Value;
            }
            await using var statement = new RunningStatement(this, command, ct);
            await statement.ExecuteAsync();
            while (await statement.NextResultAsync())
            {
            }
        }

        // A broken connection is an expected failure of the run, not a fault of the app (MySqlConnectionLostException). Placed
        // around the calls on a RunningStatement, not inside it: that class only knows Stop. A stop comes first: WaitAsync has
        // turned whatever the driver threw into OperationCanceledException when the run's token was cancelled. A call that
        // is done already costs no state machine.
        private ValueTask<T> OrFailedAsync<T>(Task<T> call)
            => call.IsCompletedSuccessfully ? new ValueTask<T>(call.Result) : AwaitOrFailedAsync(call);

        private ValueTask OrFailedAsync(Task call)
            => call.IsCompletedSuccessfully ? ValueTask.CompletedTask : new ValueTask(AwaitOrFailedAsync(call));

        private async ValueTask<T> AwaitOrFailedAsync<T>(Task<T> call)
        {
            try
            {
                return await call;
            }
            catch (Exception ex) when (MySqlConnectionLostException.IsLost(ex))
            {
                throw new MySqlConnectionLostException(ex);
            }
            catch (MySqlException ex) when (MySqlStatementException.ServerErrorOf(ex) is not null)
            {
                throw await FailedAsync(MySqlStatementException.ServerErrorOf(ex)!);
            }
        }

        private async Task AwaitOrFailedAsync(Task call)
        {
            try
            {
                await call;
            }
            catch (Exception ex) when (MySqlConnectionLostException.IsLost(ex))
            {
                throw new MySqlConnectionLostException(ex);
            }
            catch (MySqlException ex) when (MySqlStatementException.ServerErrorOf(ex) is not null)
            {
                throw await FailedAsync(MySqlStatementException.ServerErrorOf(ex)!);
            }
        }

        // ReadOnlyPlan: the statement is a plan's, in a read-only transaction (MySqlExplain), which the error's hint names.
        private sealed record Current(int Index, MySqlStatement Statement, RunningStatement Running, Warnings? Warnings, bool ReadOnlyPlan = false);

        // The script's statement that is running.
        private Current? _current;

        private async Task<MySqlStatementException> FailedAsync(MySqlException error)
        {
            var current = _current!;
            if (current.Warnings is not null)
            {
                await current.Warnings.AfterFailureAsync(current, error);
            }
            return new MySqlStatementException(error.Number, error.SqlState!, error.Message, current.Statement) { InReadOnlyPlan = current.ReadOnlyPlan };
        }

        private sealed record Warning(string Level, int Number, string Message);

        // The warnings of the script's statements, which MySQL sends only when asked (SHOW WARNINGS), for the Messages tab.
        private sealed class Warnings
        {
            // The smaller default of max_error_count (MariaDB's; MySQL has 1,024): with fewer, the server has listed them all. When a
            // script sets it lower itself, the real number isn't asked for.
            private const int MayBeCut = 64;

            private readonly MySqlQueryRunner _runner;
            private readonly Action<QueryNotice> _onNotice;
            private readonly CancellationToken _ct;
            // What the server still lists from the statements before; null when that isn't known.
            private IReadOnlyList<Warning>? _before = [];

            public Warnings(MySqlQueryRunner runner, Action<QueryNotice> onNotice, CancellationToken ct)
            {
                _runner = runner;
                _onNotice = onNotice;
                _ct = ct;
            }

            // The driver knows whether a statement without a result set had warnings, and asks by itself if someone listens: no
            // extra round trip for a script of many INSERTs. It doesn't look at the number that comes after rows, so then we ask.
            public async Task AfterAsync(Current current, bool hadResultSet, bool stoppedAtLimit, MySqlStatement? next)
            {
                if (MySqlStatementRules.AsksForWarnings(current.Statement))
                {
                    return;
                }
                // After a stop at the row limit MySQL has dropped the warnings, and MariaDB has those of rows nobody saw.
                if (stoppedAtLimit || !MySqlStatementRules.MayAskForWarnings(current.Statement, hadResultSet, next))
                {
                    _before = null;
                    return;
                }
                // A text that holds several statements (under another DELIMITER) is asked of the server: the driver keeps only the
                // warning count of the last of them, and would show the warnings of the first at the next statement.
                var fromServer = hadResultSet || current.Statement.HasSemicolon;
                var (listed, total) = await AskAsync(current.Running, fromDriver: !fromServer);
                var old = fromServer && _runner._server.IsMariaDb && MySqlStatementRules.MayKeepOldWarnings(current.Statement)
                    && (_before is null || listed.SequenceEqual(_before));
                if (fromServer || listed.Count > 0)
                {
                    _before = listed;
                }
                else if (MySqlStatementRules.ClearsWarnings(current.Statement))
                {
                    // The driver says none also when MariaDB still lists older ones, which is why they stay the last known. But an
                    // INSERT, UPDATE, DELETE, REPLACE or LOAD clears the list, so for these none means none.
                    _before = [];
                }
                if (!old)
                {
                    Report(current.Index, listed, total);
                }
            }

            // What the server says besides the error itself: MariaDB names the line in a procedure, or why a foreign key is wrong.
            public async Task AfterFailureAsync(Current current, MySqlException error)
            {
                await current.Running.DisposeAsync();
                var (listed, _) = await AskAsync(current.Running, fromDriver: false);
                // By number: MySQL can cut the two messages in the middle of a character, and then their ends differ.
                var others = listed.Where(warning => warning.Number != error.Number || warning.Level != "Error").ToList();
                Report(current.Index, others, others.Count);
            }

            private void Report(int index, IReadOnlyList<Warning> listed, long total)
            {
                // The note comes first: QueryExecution sends only the first 1,000 notices of a run, and MySQL keeps 1,024 warnings, so
                // a note behind them would never reach the user.
                if (total > listed.Count)
                {
                    _onNotice(new QueryNotice(index, "Note", string.Create(CultureInfo.InvariantCulture,
                        $"The server counted {total:N0} warnings and kept the first {listed.Count:N0} (max_error_count)."), null, null));
                }
                foreach (var warning in listed)
                {
                    _onNotice(new QueryNotice(index, warning.Level, string.Create(CultureInfo.InvariantCulture, $"{warning.Number}: {warning.Message}"), null, null));
                }
            }

            private async Task<(IReadOnlyList<Warning> Listed, long Total)> AskAsync(RunningStatement running, bool fromDriver)
            {
                try
                {
                    var listed = fromDriver ? await FromDriverAsync(running) : await FromServerAsync(running);
                    if (listed.Count < MayBeCut)
                    {
                        return (listed, listed.Count);
                    }
                    try
                    {
                        var total = await _runner.ReadRowAsync("SHOW COUNT(*) WARNINGS", reader => reader.GetValue(0).ToString(), _ct);
                        return (listed, long.Parse(total!, CultureInfo.InvariantCulture));
                    }
                    catch (Exception ex) when (ex is not ChangesKeptException && !_ct.IsCancellationRequested)
                    {
                        // Only the count failed: the warnings already read are still the user's.
                        return (listed, listed.Count);
                    }
                }
                catch (ChangesKeptException)
                {
                    // Stopped, and the server didn't answer. The script's statement was over, so there is nothing that could stay.
                    throw new OperationCanceledException("The run was stopped.", _ct);
                }
                catch (Exception) when (!_ct.IsCancellationRequested)
                {
                    // The statement itself is over. If the connection is lost, the next one says so.
                    return ([], 0);
                }
            }

            private async Task<IReadOnlyList<Warning>> FromDriverAsync(RunningStatement running)
            {
                IReadOnlyList<Warning> listed = [];
                void Listen(object sender, MySqlInfoMessageEventArgs e)
                    => listed = e.Errors.Select(error => new Warning(error.Level, (int)error.ErrorCode, error.Message)).ToList();

                _runner._connection.InfoMessage += Listen;
                try
                {
                    await running.CloseAsync();
                }
                finally
                {
                    _runner._connection.InfoMessage -= Listen;
                }
                return listed;
            }

            private async Task<IReadOnlyList<Warning>> FromServerAsync(RunningStatement running)
            {
                await running.DisposeAsync();
                var listed = new List<Warning>();
                await using var ask = new RunningStatement(_runner, new MySqlCommand("SHOW WARNINGS", _runner._connection), _ct);
                var reader = await ask.ExecuteAsync();
                while (await ask.ReadAsync())
                {
                    listed.Add(new Warning(reader.GetString(0), reader.GetInt32(1), reader.GetString(2)));
                }
                // To the end: a statement disposed before that is stopped.
                await ask.NextResultAsync();
                return listed;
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
        // LIMIT 1, here and in ChangesNothingAsync: a second connection has the server's sql_select_limit, and 0 gives no row.
        private static readonly string IsOnRunsServer = "SELECT " + string.Join(" OR ", Enumerable.Repeat(
            $"EXISTS (SELECT 1 FROM information_schema.PROCESSLIST WHERE ID = @id AND HOST = @host AND {ServerText} = @server)", 10))
            + " LIMIT 1";

        // Null when it can't be told. Then nothing is ended with KILL, and nothing is stopped at the row limit.
        private RunSession? _session;

        // What the script is read and checked with. Both are the session's own: max_allowed_packet can't be changed in a session,
        // on either server, so a statement of the script can't change it.
        private sealed record SessionValues(string SqlMode, long MaxAllowedPacket);

        // Before anything of the script runs: later the connection is busy.
        private async Task<SessionValues> StartAsync(CancellationToken ct)
        {
            try
            {
                _session = await ReadSessionAsync(ct);
                // The script, and a plan, run with the session's own row limit. Put back here, after the app's last read of rows and
                // before the next SELECT, which leaves ROW_COUNT(), FOUND_ROWS() and the like as they were. In one round trip with
                // that SELECT, whose LIMIT 1 gets its row also under a limit of 0.
                var restore = _selectLimit is { } limit ? string.Create(CultureInfo.InvariantCulture, $"SET SESSION sql_select_limit = {limit}; ") : "";
                // Last, so that no warning about information_schema is left for the script's SHOW WARNINGS.
                return (await ReadRowAsync(restore + "SELECT @@sql_mode, @@max_allowed_packet LIMIT 1",
                    reader => new SessionValues(reader.GetString(0), Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture)), ct))!;
            }
            catch (ChangesKeptException)
            {
                // The server didn't answer, but nothing of the script was sent, so there is nothing that could stay.
                throw new OperationCanceledException("The run was stopped.", ct);
            }
        }

        // CR_NET_PACKET_TOO_LARGE: the mysql client's own number when it refuses a packet before sending it.
        internal const int PacketTooLarge = 2020;

        // A statement the server won't take. The driver sends it as one packet (one byte for the command, then the text in UTF-8),
        // and the server closes the connection when it has read the packet's length. What the app sees then depends on the way
        // in between: the driver's "Error submitting 5MB packet", the server's error 1153, a lost connection, or a write that
        // never ends. WSL's relay for Docker Desktop's published ports keeps our end open and stops reading, so the driver's
        // write waits once the buffers are full, and no timeout of the driver covers a write: only Stop or the run's time limit
        // end it, by giving the connection up after 10 seconds, and that connection is never closed. Checked here instead, it is
        // never sent, the connection stays usable, and the error is the same on every way. At the very edge (MySQL's query
        // attributes add two bytes) the server still decides.
        // text: what is sent, which for a plan is more than the statement's own text.
        private static MySqlStatementException? TooLarge(string text, MySqlStatement statement, long maxAllowedPacket)
        {
            var bytes = 1L + Encoding.UTF8.GetByteCount(text);
            return bytes <= maxAllowedPacket
                ? null
                : new MySqlStatementException(PacketTooLarge, "HY000", string.Create(CultureInfo.InvariantCulture,
                    $"Got packet bigger than 'max_allowed_packet' bytes: the statement has {bytes:N0} bytes, the server takes {maxAllowedPacket:N0}. It wasn't sent."),
                    statement);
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
                command.CommandText = text + " LIMIT 1";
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
                // The reset brought the server's row limit back, or the run's is still there, and the app reads on this connection
                // until the next run.
                if (_connection.State == ConnectionState.Open)
                {
                    await using var command = new MySqlCommand(MySqlClient.NoSelectLimitSql, _connection) { CommandTimeout = (int)ShortWait.TotalSeconds };
                    await command.ExecuteNonQueryAsync();
                }
            }
            catch (Exception)
            {
                // Closed rather than left with a limit that would cut the app's reads without a word.
                await _connection.CloseAsync();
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
            private readonly string _gaveUp;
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

            // gaveUp: what the run says when the connection is given up (OrGiveUpAsync). A parameter, not the runner's, because
            // the text belongs to the one statement that runs read-only (StreamPlan's GaveUpReadOnly).
            public RunningStatement(MySqlQueryRunner runner, MySqlCommand command, CancellationToken ct, string gaveUp = GaveUp)
            {
                _runner = runner;
                _command = command;
                _ct = ct;
                _gaveUp = gaveUp;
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

            // Closes the reader while Stop still works. When someone listens to InfoMessage, the driver asks the server for the
            // warnings here, and it does that synchronously: hence the thread of its own.
            public Task CloseAsync() => WaitAsync(Task.Run(() => CloseAsync(_reader!)));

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
                    throw new ChangesKeptException(_gaveUp, null);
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
