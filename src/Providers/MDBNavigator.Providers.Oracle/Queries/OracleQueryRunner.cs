using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    // Runs a script statement by statement (OracleScriptSplitter), as the other servers' runners do, and streams every result set, also the
    // cursors that a block returns (DBMS_SQL.RETURN_RESULT). What differs:
    // - The driver never commits by itself (AutoCommit is off): with its own autocommit an update that was stopped while it waited for a
    //   locked row was saved later. The app commits each statement after the server has said that it succeeded, unless the script has a
    //   COMMIT or the like of its own; then nothing is committed but by the script (spec, decision 4).
    // - After a statement the app asks for what it printed (OracleOutput), and for the mistakes of what it created (OracleCompileErrors).
    // - Stop and the time limits: OracleRunningStatement.
    // - Every run ends with a rollback, and its connection never goes back to the pool, because a script can change its session.
    // - StreamPlan sends one statement (OracleExplain) and a few of the app's own around it, each through OracleRunningStatement. Nothing of it
    //   is ever committed.
    internal sealed class OracleQueryRunner : IQueryRunner
    {
        // A batch is sent when it has batchSize rows or its values reach this many bytes.
        private const int BatchTargetBytes = 1024 * 1024;

        // Rows per round trip for a result with cursors in its rows: the server opens all of a round trip's at once.
        private const int RowsWithCursors = 50;

        // What the app asks by itself is left to the background so long after a Stop, and the rollback at the end of a run after this long.
        private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(5);

        internal const string RolledBack = "What the script had not committed was rolled back.";
        internal const string SavingUnknown = "The server didn't confirm that it saved the changes, so it isn't known whether it did.";
        internal const string SavedOnlyWithIt = "What the script had changed before it and not committed is saved only if this statement commits.";

        private readonly OracleConnection _connection;
        private readonly OracleConnections _connections;
        private readonly OracleSession _session;

        public OracleQueryRunner(OracleConnection connection, OracleConnections connections, OracleSession session)
        {
            _connection = connection;
            _connections = connections;
            _session = session;
        }

        // Whether statements that ended have changed something that isn't committed: only in a script with its own transaction.
        private bool _uncommitted;

        private OracleStatementKind? _givenUp;

        private OracleOutput _output = new();

        // The server's words when what the statement created has mistakes in it; null when it hasn't.
        private string? _compiledWithErrors;

        // The connection was lost, or given up, while something was on its way that can save: nobody knows what became of the changes.
        private bool _outcomeUnknown;

        // Set when something on the connection didn't end: over when the connection may be closed. Null: now.
        internal Task? StillBusy { get; private set; }

        public Task ServerWork => StillBusy ?? Task.CompletedTask;

        public async IAsyncEnumerable<QueryStreamItem> StreamQuery(string script, int batchSize, int? commandTimeoutSeconds = null, int? maxRowsPerResultSet = null,
            int? maxRowBytes = null, QueryStreamStats? stats = null, Action<QueryNotice>? onNotice = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            // Refuses a script with a command that nobody here knows, before anything has run.
            var parts = OracleScriptSplitter.Split(script);
            var statements = parts.Statements;
            var index = 0;
            void Notify(string severity, string message, bool isOutcome = false, string? hint = null)
                => onNotice?.Invoke(new QueryNotice(Math.Clamp(index, 0, Math.Max(statements.Count - 1, 0)), severity, message, null, hint) { IsOutcome = isOutcome });
            void NotifyAll(IEnumerable<OracleMessage> messages)
            {
                foreach (var message in messages)
                {
                    Notify(message.Severity, message.Text, hint: message.Hint);
                }
            }
            void OnInfo(object sender, OracleInfoMessageEventArgs e)
            {
                if (e.Errors.Cast<OracleError>().Any(error => OracleCompileErrors.IsNotice(error.Number)))
                {
                    _compiledWithErrors = e.Message;
                }
                else
                {
                    Notify(OracleCompileErrors.Warning, e.Message);
                }
            }

            _connection.AutoCommit = false;
            _connection.InfoMessage += OnInfo;
            try
            {
                _uncommitted = false;
                _outcomeUnknown = false;
                _output = new OracleOutput();
                // Result sets are numbered per run, from 0 and without gaps.
                var nextResultSetIndex = 0;
                for (; index < statements.Count; index++)
                {
                    foreach (var note in parts.Notes.Where(note => note.Before == index))
                    {
                        Notify(note.Severity, note.Message);
                    }
                    // A run stopped between two statements doesn't start the next one.
                    ct.ThrowIfCancellationRequested();

                    var statement = statements[index];
                    yield return new StatementStarted
                    {
                        StatementIndex = index,
                        StatementCount = statements.Count,
                        Line = statement.Line,
                        Offset = statement.Offset,
                        PrefixLength = statement.PrefixLength
                    };

                    var clock = Stopwatch.StartNew();
                    long statementRows = 0;
                    var resultSetCount = 0;
                    var recordsAffected = -1;
                    _compiledWithErrors = null;
                    _output.Expect(statement.Kind);
                    // Not kept for a second run: the connection is closed after this one.
                    var command = new OracleCommand(statement.Text, _connection)
                    {
                        AddToStatementCache = false,
                        InitialLOBFetchSize = OracleCellValue.LobPrefetch,
                        InitialLONGFetchSize = OracleCellValue.LongFetch(maxRowBytes)
                    };
                    if (statement.IsCommit)
                    {
                        // Stop came while the browser was told: never committed.
                        ct.ThrowIfCancellationRequested();
                        await SaveAsync(() => command.ExecuteNonQuery(), statement, ct);
                        command.Dispose();
                    }
                    else
                    {
                        await using var running = Running(command, statement, commandTimeoutSeconds ?? 0, ct);
                        var reader = await OrFailedAsync(running, running.ExecuteAsync(), isReading: false);
                        recordsAffected = reader.RecordsAffected;
                        do
                        {
                            // A statement without columns (INSERT, a block that returns nothing) has no result set.
                            if (reader.FieldCount == 0)
                            {
                                break;
                            }
                            // For a column of an object type the driver asks the server.
                            var columns = await OrFailedAsync(running, running.RunAsync(() => Task.FromResult(OracleCellValue.ColumnsOf(reader))));
                            if (columns.Any(column => column.Type == OracleDbType.RefCursor))
                            {
                                reader.RowsToFetchPerRoundTrip = RowsWithCursors;
                            }
                            var resultSetIndex = nextResultSetIndex++;
                            resultSetCount++;
                            long resultRows = 0;
                            for (var batchIndex = 0; ; batchIndex++)
                            {
                                var left = maxRowsPerResultSet.HasValue ? maxRowsPerResultSet.Value - resultRows : long.MaxValue;
                                var (rows, isLast, isCut) = await OrFailedAsync(running, running.RunAsync(() => ReadBatchAsync(running, reader, columns, batchSize, left, maxRowBytes)));
                                resultRows += rows.Count;
                                statementRows += rows.Count;
                                if (stats != null)
                                {
                                    stats.RowCount += rows.Count;
                                    stats.Truncated |= isCut;
                                }
                                yield return new QueryBatch
                                {
                                    StatementIndex = index,
                                    ResultSetIndex = resultSetIndex,
                                    IsFirstBatch = batchIndex == 0,
                                    IsLastBatch = isLast,
                                    BatchIndex = batchIndex,
                                    Columns = batchIndex == 0 ? columns.Select(column => column.Info).ToArray() : null,
                                    Rows = rows,
                                    Truncated = isCut
                                };
                                if (isLast)
                                {
                                    break;
                                }
                            }
                        }
                        while (await OrFailedAsync(running, running.RunAsync(() => reader.NextResultAsync(CancellationToken.None))));
                        // Closed here, so that no Cancel can hit the commit.
                        await running.DisposeAsync();
                    }

                    // Only when there is something to end: a plain query costs no round trip more.
                    if (!parts.HasOwnTransaction && _connection.IsInTransaction)
                    {
                        // Stopped after its last row: never committed.
                        if (statement.Kind != OracleStatementKind.Other)
                        {
                            ct.ThrowIfCancellationRequested();
                        }
                        await SaveAsync(_connection.Commit, null, ct);
                    }
                    // After the commit: one that failed has undone them.
                    if (stats != null && recordsAffected >= 0)
                    {
                        // As a long: the driver's own number is an int, and their sum must not turn negative.
                        stats.RecordsAffected = (int)Math.Min((long)Math.Max(stats.RecordsAffected, 0) + recordsAffected, int.MaxValue);
                    }
                    // A query's transaction (SET TRANSACTION READ ONLY, FOR UPDATE) has nothing in it that could be lost, and the server gives
                    // every transaction a name, so it can't be asked.
                    _uncommitted = _connection.IsInTransaction
                        && (_uncommitted || statement.Kind == OracleStatementKind.Block || statement.Kind == OracleStatementKind.Change && recordsAffected != 0);
                    clock.Stop();
                    // Only now, when the statement is saved: nothing that goes wrong here may undo it. After a Stop the end of the run reads the lines.
                    if (_compiledWithErrors is { } warning)
                    {
                        var mistakes = await AskAsync(() => OracleCompileErrors.Read(_connection, statement, script, _session.Charset), ct);
                        NotifyAll(mistakes.Count > 0 ? mistakes : [new OracleMessage(OracleCompileErrors.Warning, warning)]);
                    }
                    if (_output.IsPending && OracleOutput.MayRead(index + 1 < statements.Count ? statements[index + 1] : null))
                    {
                        NotifyAll(await AskAsync(() => _output.Read(_connection), ct));
                    }
                    yield return new StatementFinished
                    {
                        StatementIndex = index,
                        Line = statement.Line,
                        Offset = statement.Offset,
                        RowCount = statementRows,
                        ResultSetCount = resultSetCount,
                        RecordsAffected = recordsAffected,
                        ElapsedMs = clock.ElapsedMilliseconds,
                        IsAfterStop = ct.IsCancellationRequested
                    };
                }
                foreach (var note in parts.Notes.Where(note => note.Before >= statements.Count))
                {
                    Notify(note.Severity, note.Message);
                }
            }
            finally
            {
                var (isUndone, printed) = await EndRunAsync();
                NotifyAll(printed);
                if (isUndone)
                {
                    Notify(OracleCompileErrors.Warning, RolledBack, isOutcome: true);
                }
                _connection.InfoMessage -= OnInfo;
            }
        }

        public async IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var statement = OracleExplain.Check(OracleScriptSplitter.Split(script).Statements, analyze);
            _connection.AutoCommit = false;
            _uncommitted = false;
            _output = new OracleOutput();
            try
            {
                yield return new StatementStarted { StatementIndex = 0, StatementCount = 1, Line = statement.Line, Offset = statement.Offset };

                var limit = commandTimeoutSeconds ?? 0;
                var plan = analyze ? await AnalyzeAsync(statement, limit, ct) : await ExplainAsync(statement, limit, ct);
                // Refused rather than cut: a cut JSON can't be read.
                var size = Encoding.UTF8.GetByteCount(plan);
                if (maxRowBytes.HasValue && size > maxRowBytes.Value)
                {
                    throw new InvalidScriptException(
                        $"The plan is {CutCellText.Size(size)}, more than this server's limit of {CutCellText.Size(maxRowBytes.Value)} per row (QueryExecution:MaxRowBytes).");
                }
                yield return new QueryBatch
                {
                    StatementIndex = 0,
                    ResultSetIndex = 0,
                    IsFirstBatch = true,
                    IsLastBatch = true,
                    BatchIndex = 0,
                    // The type name tells the UI which plan format this is.
                    Columns = [new ColumnInfo("QUERY PLAN", DbTypeCategory.Json, OracleExplain.Format)],
                    Rows = [[plan]]
                };
            }
            finally
            {
                await EndRunAsync();
            }
        }

        private async Task<string> ExplainAsync(OracleStatement statement, int limitSeconds, CancellationToken ct)
        {
            try
            {
                await using var running = Running(new OracleCommand(statement.Text, _connection) { AddToStatementCache = false }, statement, limitSeconds, ct);
                await OrFailedAsync(running, running.ExecuteAsync(), isReading: false);
            }
            catch (OracleStatementException ex) when (OracleExplain.IsNoPlanTable(ex.Number))
            {
                throw new InvalidScriptException(OracleExplain.NoPlanTableMessage);
            }
            catch (OracleStatementException ex) when (ex.Number == OracleExplain.NoRightUnderneath)
            {
                throw new OracleStatementException(ex.Message, ex.Number, ex.Place, OracleExplain.UnderlyingHint);
            }
            catch (OracleStatementException ex) when (ex.Number == OracleExplain.NotExplained)
            {
                // Without a place: the one the server gives is behind the statement's last character (tried).
                throw new OracleStatementException(ex.Message, ex.Number, null, OracleExplain.NotExplainedHint);
            }
            return await ReadStepsAsync(OracleExplain.EstimateQuery, [], null, limitSeconds, ct);
        }

        // The query as the user wrote it, without a mark of the app's in it: for another text Oracle could choose another plan.
        private async Task<string> AnalyzeAsync(OracleStatement statement, int limitSeconds, CancellationToken ct)
        {
            OracleParameter[] Me() => [new("sid", _session.Sid), new("audsid", _session.AuditId)];
            try
            {
                await AskOwnAsync(OracleExplain.RightsQuery, [new("sid", _session.Sid)], reader => reader.Read(), limitSeconds, ct);
            }
            catch (OracleStatementException ex) when (OracleExplain.IsNoRight(ex.Number))
            {
                throw new InvalidScriptException(OracleExplain.NoRightToAnalyzeMessage);
            }
            await AskOwnAsync(OracleExplain.Setup, [], _ => true, limitSeconds, ct);

            double elapsedMs;
            try
            {
                var cursors = await CursorColumnsAsync(statement, limitSeconds, ct);
                // The app's own clock, with the way of the rows to the app in it: the time of a function in the select list is in no step.
                var clock = Stopwatch.StartNew();
                await using (var running = Running(new OracleCommand(statement.Text, _connection) { AddToStatementCache = false }, statement, limitSeconds, ct))
                {
                    var reader = await OrFailedAsync(running, running.ExecuteAsync(), isReading: false);
                    await OrFailedAsync(running, running.RunAsync(() => ReadToEndAsync(running, reader, cursors)));
                }
                elapsedMs = clock.Elapsed.TotalMilliseconds;
            }
            catch (OracleStatementException ex) when (OracleExplain.AnalyzeHint(ex.Number) is { } hint)
            {
                throw new OracleStatementException(ex.Message, ex.Number, ex.Place, hint);
            }

            var last = await AskOwnAsync(OracleExplain.LastQuery, Me(),
                reader => reader.Read() && !reader.IsDBNull(0) && !reader.IsDBNull(1) ? (Id: reader.GetString(0), Child: reader.GetInt64(1), Address: reader.GetString(2)) : default, limitSeconds, ct);
            return last.Id is null
                ? throw new InvalidScriptException(OracleExplain.NoStatisticsMessage)
                : await ReadStepsAsync(OracleExplain.MeasuredQuery, [new("id", last.Id), new("child", last.Child), new("address", last.Address)], elapsedMs, limitSeconds, ct);
        }

        // Which columns are cursors. The query is only described for that, and runs later: when it is asked for the type of an
        // object column, the driver asks the server, and after that LastQuery would find that question instead of the user's query (tried).
        private async Task<List<int>> CursorColumnsAsync(OracleStatement statement, int limitSeconds, CancellationToken ct)
        {
            await using var running = Running(new OracleCommand(statement.Text, _connection) { AddToStatementCache = false }, statement, limitSeconds, ct);
            return await OrFailedAsync(running, running.RunAsync(() =>
            {
                using var reader = running.Describe();
                return Task.FromResult(Enumerable.Range(0, reader.FieldCount).Where(i => reader.GetDataTypeName(i) == "RefCursor").ToList());
            }), isReading: false);
        }

        // Every row, and no value of it: a large one stays in the server. A row's cursors are open there until they are closed, and a session
        // may have only so many.
        private static async Task<bool> ReadToEndAsync(OracleRunningStatement running, OracleDataReader reader, List<int> cursors)
        {
            if (cursors.Count > 0)
            {
                reader.RowsToFetchPerRoundTrip = RowsWithCursors;
            }
            // Rows that are here already don't hear of a Cancel.
            while (!running.IsStopping && await reader.ReadAsync(CancellationToken.None))
            {
                foreach (var column in cursors)
                {
                    if (!reader.IsDBNull(column))
                    {
                        reader.GetOracleRefCursor(column).Dispose();
                    }
                }
            }
            return true;
        }

        private async Task<string> ReadStepsAsync(string sql, OracleParameter[] parameters, double? elapsedMs, int limitSeconds, CancellationToken ct)
        {
            var (steps, otherXml) = await AskOwnAsync(sql, parameters, reader =>
            {
                var read = new List<OraclePlanStep>();
                string? other = null;
                while (reader.Read())
                {
                    string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
                    double? Number(int i) => reader.IsDBNull(i) ? null : reader.GetDouble(i);
                    double? Measured(int i) => elapsedMs is null ? null : Number(OracleExplain.EstimateColumns + i);
                    read.Add(new OraclePlanStep(reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), Text(2) ?? "", Text(3), Text(4), Text(5), Text(6), Text(7),
                        Number(8), Number(9), Number(10), Number(11), Text(12), Text(13), Text(14), Text(15), Text(16),
                        Measured(0), Measured(1), Measured(2), Measured(3), Measured(4), Measured(5), Measured(6), Measured(7)));
                    other ??= Text(17);
                }
                return (read, other);
            }, limitSeconds, ct);
            return steps.Count > 0
                ? OracleExplain.ToJson(steps, otherXml, elapsedMs)
                : throw new InvalidScriptException(OracleExplain.NoStatisticsMessage);
        }

        // Statements of the app's own around the plan's. Stop, the time limit and giving up work for them too; their errors have no place in the script.
        private async Task<T> AskOwnAsync<T>(string sql, OracleParameter[] parameters, Func<OracleDataReader, T> read, int limitSeconds, CancellationToken ct)
        {
            var command = new OracleCommand(sql, _connection) { AddToStatementCache = false, BindByName = true, InitialLOBFetchSize = OracleCellValue.LobPrefetch };
            command.Parameters.AddRange(parameters);
            await using var running = Running(command, new OracleStatement(sql, 1, 0, OracleStatementKind.Query), limitSeconds, ct);
            var reader = await OrFailedAsync(running, running.ExecuteAsync(), isReading: false, isOwn: true);
            return await OrFailedAsync(running, running.RunAsync(() => Task.FromResult(read(reader))), isOwn: true);
        }

        private OracleRunningStatement Running(OracleCommand command, OracleStatement statement, int limitSeconds, CancellationToken ct)
            => new(command, statement, over => OracleSessionCancel.RunAsync(_connections, _session, over), limitSeconds, ct);

        // Rows until the batch is full, the result ends or left is reached. One more row is read then, only to learn whether there is one:
        // a result of exactly the limit is complete. The rest is never fetched: Oracle sends rows only when they are asked for.
        private static async Task<(IReadOnlyList<object?[]> Rows, bool IsLast, bool IsCut)> ReadBatchAsync(OracleRunningStatement running, OracleDataReader reader,
            OracleCellValue.Column[] columns, int batchSize, long left, int? maxRowBytes)
        {
            var rows = new List<object?[]>(batchSize);
            long bytes = 0;
            while (rows.Count < batchSize && bytes < BatchTargetBytes)
            {
                // Rows that are here already don't hear of a Cancel.
                if (running.IsStopping || !await reader.ReadAsync(CancellationToken.None))
                {
                    return (rows, true, false);
                }
                if (rows.Count >= left)
                {
                    return (rows, true, true);
                }
                var (row, rowBytes) = OracleCellValue.ReadRow(reader, columns, maxRowBytes);
                rows.Add(row);
                bytes += rowBytes;
            }
            return (rows, false, false);
        }

        // isReading: the statement has run, and this reads what it returned. isOwn: the statement is the app's, not the script's.
        private async Task<T> OrFailedAsync<T>(OracleRunningStatement running, Task<T> call, bool isReading = true, bool isOwn = false)
        {
            try
            {
                return await call;
            }
            catch (ChangesKeptException ex)
            {
                StillBusy = FinishAsync(running.LeftBehind!);
                _givenUp = running.Kind;
                // Such a statement can commit what was before it, so "rolled back" can't be said, and silence would hide it.
                if (_uncommitted && running.Kind is (OracleStatementKind.Block or OracleStatementKind.Other))
                {
                    throw new ChangesKeptException($"{ex.Message} {SavedOnlyWithIt}", ex.InnerException);
                }
                throw;
            }
            catch (Exception ex) when (_uncommitted && running.Kind is (OracleStatementKind.Block or OracleStatementKind.Other) && OracleErrors.IsLost(ex, _connection))
            {
                // A block can commit, and a CREATE commits what was before it.
                _outcomeUnknown = true;
                throw new ChangesKeptException(SavingUnknown, OracleErrors.Of(ex, _connection, running.Statement, _session.Charset));
            }
            catch (Exception ex) when (!running.IsStopping)
            {
                throw OracleErrors.Of(ex, _connection, isOwn ? null : running.Statement, _session.Charset, isReading);
            }
        }

        // What the app asks by itself after a statement. Never fails the run, and not at all after a Stop.
        private async Task<IReadOnlyList<OracleMessage>> AskAsync(Func<IReadOnlyList<OracleMessage>> ask, CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                return [];
            }
            var asking = Task.Run(ask, CancellationToken.None);
            if (!await EndsAsync(asking, ShortWait, ct))
            {
                // Given up as a query is: nothing in it could be saved.
                StillBusy = FinishAsync(asking);
                _givenUp = OracleStatementKind.Query;
                return [];
            }
            try
            {
                return await asking;
            }
            catch (Exception)
            {
                // No right to ask, or the connection is lost, which the next statement says.
                return [];
            }
        }

        // Waits for a call that is never cancelled. False: Stop came, and it wasn't over so long after that.
        private static async Task<bool> EndsAsync(Task call, TimeSpan afterStop, CancellationToken ct)
        {
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using (ct.Register(() => stopped.TrySetResult()))
            {
                return await Task.WhenAny(call, stopped.Task) == call
                    || await Task.WhenAny(call, Task.Delay(afterStop, CancellationToken.None)) == call;
            }
        }

        // The app's commit, or the script's own. It is never cancelled: nobody would know then whether it happened. After a Stop it still
        // has 10 seconds. typed: the script's own.
        private async Task SaveAsync(Action save, OracleStatement? typed, CancellationToken ct)
        {
            var saving = Task.Run(save, CancellationToken.None);
            if (!await EndsAsync(saving, OracleRunningStatement.GiveUpAfter, ct))
            {
                StillBusy = FinishAsync(saving);
                _outcomeUnknown = true;
                throw new ChangesKeptException(SavingUnknown, null);
            }
            try
            {
                await saving;
            }
            catch (Exception ex) when (OracleErrors.IsLost(ex, _connection))
            {
                _outcomeUnknown = true;
                throw new ChangesKeptException(SavingUnknown, OracleErrors.Of(ex, _connection, typed, _session.Charset));
            }
            catch (Exception ex)
            {
                // A constraint that is checked only now (DEFERRABLE): Oracle has rolled the changes back.
                throw OracleErrors.Of(ex, _connection, typed, _session.Charset);
            }
        }

        // Rolls back what is open, and makes the pool close the connection instead of keeping it: a script can change its session (the
        // language, the schema, a role, package variables). IsUndone: something of a script with its own transaction was undone. Printed: the lines that
        // nobody has read yet, of a statement that failed or was stopped.
        private async Task<(bool IsUndone, IReadOnlyList<OracleMessage> Printed)> EndRunAsync()
        {
            if (StillBusy is not null)
            {
                // The statement that was given up says what becomes of it, and of the others when it can commit them.
                return (_uncommitted && _givenUp is (OracleStatementKind.Query or OracleStatementKind.Change or OracleStatementKind.Transaction), []);
            }
            // A CREATE that failed may have committed what was before it, and a COMMIT that failed has rolled it back.
            var undone = _uncommitted && !_outcomeUnknown && (_connection.State != ConnectionState.Open || _connection.IsInTransaction);
            var end = Task.Run(() =>
            {
                var printed = ReadRest();
                RollBack();
                return printed;
            });
            if (await Task.WhenAny(end, Task.Delay(ShortWait)) != end)
            {
                StillBusy = end;
                return (undone, []);
            }
            return (undone, await end);
        }

        // Never throws. Twice, for the reason that RollBack has.
        private IReadOnlyList<OracleMessage> ReadRest()
        {
            for (var attempt = 0; attempt < 2 && _output.IsPending && _connection.State == ConnectionState.Open; attempt++)
            {
                try
                {
                    return _output.Read(_connection);
                }
                catch (Exception)
                {
                    // No right to ask, or the connection is lost.
                }
            }
            return [];
        }

        // Never throws. Twice, because a Cancel that came too late for its statement can hit the first one.
        private void RollBack()
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (_connection.State == ConnectionState.Open && _connection.IsInTransaction)
                    {
                        _connection.Rollback();
                    }
                    break;
                }
                catch (Exception)
                {
                    // Closing it without a commit undoes the changes too.
                }
            }
            try
            {
                OracleConnection.ClearPool(_connection);
            }
            catch (Exception)
            {
                // It is lost, and the pool doesn't keep it either.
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
            RollBack();
        }
    }
}
