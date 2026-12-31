using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.Oracle
{
    // Runs a script statement by statement (OracleScriptSplitter), as the other servers' runners do, and streams every result set, also the
    // cursors that a block returns (DBMS_SQL.RETURN_RESULT). What differs:
    // - The driver never commits by itself (AutoCommit is off): with its own autocommit an update that was stopped while it waited for a
    //   locked row was saved later. The app commits each statement after the server has said that it succeeded, unless the script has a
    //   COMMIT or the like of its own; then nothing is committed but by the script (spec, decision 4).
    // - Stop and the time limits: OracleRunningStatement.
    // - Every run ends with a rollback, and its connection never goes back to the pool, because a script can change its session.
    // Plans come with 2.21h.
    internal sealed class OracleQueryRunner : IQueryRunner
    {
        // A batch is sent when it has batchSize rows or its values reach this many bytes.
        private const int BatchTargetBytes = 1024 * 1024;

        // Rows per round trip for a result with cursors in its rows: the server opens all of a round trip's at once.
        private const int RowsWithCursors = 50;

        // The rollback at the end of a run is left to the background after this long.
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
            void Notify(string severity, string message, bool isOutcome = false)
                => onNotice?.Invoke(new QueryNotice(Math.Clamp(index, 0, Math.Max(statements.Count - 1, 0)), severity, message, null, null) { IsOutcome = isOutcome });
            // "Created with compilation errors" (ORA-24344) is all that the server says by itself.
            void OnInfo(object sender, OracleInfoMessageEventArgs e) => Notify("WARNING", e.Message);

            _connection.AutoCommit = false;
            _connection.InfoMessage += OnInfo;
            try
            {
                _uncommitted = false;
                _outcomeUnknown = false;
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
                        await SaveAsync(() => command.ExecuteNonQuery(), ct);
                        command.Dispose();
                    }
                    else
                    {
                        await using var running = new OracleRunningStatement(command, statement.Kind, over => OracleSessionCancel.RunAsync(_connections, _session, over),
                            commandTimeoutSeconds ?? 0, ct);
                        var reader = await OrFailedAsync(running, running.ExecuteAsync());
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
                        await SaveAsync(_connection.Commit, ct);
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
                if (await EndRunAsync())
                {
                    Notify("WARNING", RolledBack, isOutcome: true);
                }
                _connection.InfoMessage -= OnInfo;
            }
        }

        public IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null,
            CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.Oracle, DatabaseFeature.Plan);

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

        private async Task<T> OrFailedAsync<T>(OracleRunningStatement running, Task<T> call)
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
                throw new ChangesKeptException(SavingUnknown, OracleErrors.Of(ex, _connection));
            }
            catch (Exception ex) when (!running.IsStopping)
            {
                throw OracleErrors.Of(ex, _connection);
            }
        }

        // The app's commit, or the script's own. It is never cancelled: nobody would know then whether it happened. After a Stop it still
        // has 10 seconds.
        private async Task SaveAsync(Action save, CancellationToken ct)
        {
            var saving = Task.Run(save, CancellationToken.None);
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using (ct.Register(() => stopped.TrySetResult()))
            {
                if (await Task.WhenAny(saving, stopped.Task) != saving
                    && await Task.WhenAny(saving, Task.Delay(OracleRunningStatement.GiveUpAfter, CancellationToken.None)) != saving)
                {
                    StillBusy = FinishAsync(saving);
                    _outcomeUnknown = true;
                    throw new ChangesKeptException(SavingUnknown, null);
                }
            }
            try
            {
                await saving;
            }
            catch (Exception ex) when (OracleErrors.IsLost(ex, _connection))
            {
                _outcomeUnknown = true;
                throw new ChangesKeptException(SavingUnknown, OracleErrors.Of(ex, _connection));
            }
            catch (Exception ex)
            {
                // A constraint that is checked only now (DEFERRABLE): Oracle has rolled the changes back.
                throw OracleErrors.Of(ex, _connection);
            }
        }

        // Rolls back what is open, and makes the pool close the connection instead of keeping it: a script can change its session (the
        // language, the schema, a role, package variables). True: something of a script with its own transaction was undone.
        private async Task<bool> EndRunAsync()
        {
            if (StillBusy is not null)
            {
                // The statement that was given up says what becomes of it, and of the others when it can commit them.
                return _uncommitted && _givenUp is (OracleStatementKind.Query or OracleStatementKind.Change or OracleStatementKind.Transaction);
            }
            // A CREATE that failed may have committed what was before it, and a COMMIT that failed has rolled it back.
            var undone = _uncommitted && !_outcomeUnknown && (_connection.State != ConnectionState.Open || _connection.IsInTransaction);
            var end = Task.Run(RollBack);
            if (await Task.WhenAny(end, Task.Delay(ShortWait)) != end)
            {
                StillBusy = end;
            }
            return undone;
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
