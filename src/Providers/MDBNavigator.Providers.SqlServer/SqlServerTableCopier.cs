using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Runtime.ExceptionServices;
using static MDBNavigator.Providers.SqlServer.SqlServerIdentifier;

namespace MDBNavigator.Providers.SqlServer
{
    // Copies a table from another SQL Server database into this client's, as PostgresTableCopier does: the rows go server to
    // server through this process, one SELECT into one SqlBulkCopy, and are never held in memory. What is made and what may
    // be copied is worked out first (SqlServerTableCopySql).
    // - Nothing is written unless everything is: on the target, the table, the rows and the primary key are one
    //   transaction. Nothing here ever drops, empties or changes a table that exists.
    // - The source only gets SELECTs. One of them reads all rows, at SNAPSHOT when the database allows that.
    // - Before the commit three counts must agree: the rows the source says it sent, the rows that went through here, and
    //   the rows the target says it inserted.
    internal sealed class SqlServerTableCopier : ITableCopier
    {
        // How long a stopped or failed copy may take to end and roll back before the user gets the answer. SqlBulkCopy
        // doesn't stop inside a long value or while the target waits for a lock, and nothing stops a rollback. The rest then
        // goes on without the user: what is left can only roll back.
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

        // How much longer, after Patience, a stopped copy whose target has triggers may take to end. A trigger may have saved the
        // rows, so only the copy's end says what became of it; but another session's lock could hold the copy for ever, and
        // with it one of the two copy slots. After this the user is told that it isn't known. A field, so that a test can
        // shorten it.
        internal static TimeSpan TriggerPatience = TimeSpan.FromSeconds(30);

        // How often onProgress is called; the caller thins it out (TableCopyLimits.ProgressIntervalMs).
        private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

        private const int NotifyAfterRows = 1000;

        // More BEGINs than one, so a trigger's COMMIT takes one off the count instead of committing the copy. This and the
        // marker table are as in SqlServerGuardedTransaction and SqlServerQueryRunner.BeginAnalyze, but not the same code: a bulk
        // insert is no statement to wrap. Nor is the marker raised for each step as there: SqlBulkCopy refuses a transaction
        // that a trigger has put in the place of the copy's, so a step after such a trigger never gets through.
        private const int Transactions = 32;

        // What a copy is doing, for Stop (Copy._state).
        private const int Copying = 0;
        private const int Saving = 1;
        private const int GivenUp = 2;

        private readonly SqlServerClient _client;
        private readonly SqlConnection _connection;

        public SqlServerTableCopier(SqlServerClient client, SqlConnection connection)
        {
            _client = client;
            _connection = connection;
        }

        public async Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
        {
            if (source is not SqlServerClient sqlSource)
            {
                throw new InvalidScriptException("Copying between different database types is not supported yet.");
            }
            if (SqlServerTableCopySql.NameProblem(spec.TargetTable) is { } problem)
            {
                throw new InvalidScriptException(problem);
            }

            var copy = new Copy(_client, _connection, sqlSource.Connection, spec, onStarted, onProgress, ct);
            var work = Task.Run(copy.RunAsync, CancellationToken.None);
            if (await Task.WhenAny(work, PatienceEndsAsync(ct)) != work)
            {
                if (copy.TryGiveUp())
                {
                    // Stopped, and the copy doesn't react. Both connections stay with it until it ends.
                    _client.DisposeAfter(work);
                    sqlSource.DisposeAfter(work);
                    throw new OperationCanceledException(ct);
                }
                // A trigger could have saved the rows: the end of the copy says, so it is waited for, but not for ever. Not when
                // the copy is being saved (TryLeave is false then): that has no reason to take long.
                if (await Task.WhenAny(work, Task.Delay(TriggerPatience)) != work && copy.TryLeave() && !work.IsCompleted)
                {
                    // Left to end by itself, with both connections: they are disposed only after it has rolled back (and cleared
                    // the target's pool), so neither goes back to the pool with the transaction open.
                    _client.DisposeAfter(work);
                    sqlSource.DisposeAfter(work);
                    throw new ChangesKeptException("The copy was stopped, but SQL Server hasn't ended it yet, so it isn't known whether a trigger saved the rows. Check the table before you copy again.",
                        new OperationCanceledException(ct));
                }
            }
            return await work;
        }

        // Ends some time after Stop; never without one.
        private static async Task PatienceEndsAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            await Task.Delay(Patience, CancellationToken.None);
        }

        // One copy and its state.
        private sealed class Copy
        {
            private readonly SqlServerClient _targetClient;
            private readonly SqlConnection _target;
            private readonly SqlConnection _source;
            private readonly Guid _sourceId;
            private readonly TableCopySpec _spec;
            private readonly Func<TableCopyStarted, Task> _onStarted;
            private readonly Func<long, Task> _onProgress;
            private readonly CancellationToken _ct;
            private SqlTransaction? _targetTransaction;
            private int _state = Copying;
            // Triggers that may run during the copy: the target table's, or for a new table the target database's.
            private volatile bool _hasTriggers;
            private long _rows;

            public Copy(SqlServerClient targetClient, SqlConnection target, SqlConnection source, TableCopySpec spec,
                Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct)
            {
                _targetClient = targetClient;
                _target = target;
                _source = source;
                _sourceId = source.ClientConnectionId;
                _spec = spec;
                _onStarted = onStarted;
                _onProgress = onProgress;
                _ct = ct;
            }

            private string TargetName => $"{_spec.TargetSchema}.{_spec.TargetTable}";
            private string Trigger => _spec.Mode == TableCopyMode.Create ? $"trigger of the database {_target.Database}" : $"trigger of {TargetName}";
            private string Written => _spec.Mode == TableCopyMode.Create ? "the table" : "the rows";

            // Whether the copy can be left alone, because all it can still do is roll back. Not while it is being saved, and not
            // when a trigger could save it (EndTargetAsync): then only its end says what became of it.
            public bool TryGiveUp() => !_hasTriggers && TryLeave();

            // The same, also with triggers, for the caller who has waited long enough for them (TriggerPatience).
            public bool TryLeave() => Interlocked.CompareExchange(ref _state, GivenUp, Copying) == Copying;

            public async Task<TableCopyResult> RunAsync()
            {
                try
                {
                    var result = await CopyAsync();
                    await EndSourceAsync();
                    return result;
                }
                catch (Exception ex)
                {
                    // Which connection broke is asked before the sessions are ended.
                    var failure = Explained(ex);
                    await EndSourceAsync();
                    var rollback = EndTargetAsync(ex);
                    if (!_hasTriggers && await Task.WhenAny(rollback, Task.Delay(Patience)) != rollback)
                    {
                        // A long rollback: nothing can stop it or change what it leaves.
                        _targetClient.DisposeAfter(rollback);
                    }
                    else if (await rollback is { } kept)
                    {
                        throw new ChangesKeptException(kept, ex);
                    }
                    ExceptionDispatchInfo.Throw(failure);
                    throw;
                }
            }

            private async Task<TableCopyResult> CopyAsync()
            {
                // ---- What is there ----
                var state = await _source.QuerySingleAsync<SourceState>(Command(StateSql, new { schema = _spec.SourceSchema, table = _spec.SourceTable }));
                if (state.TableId is null)
                {
                    throw new DatabaseObjectNotFoundException($"Table {_spec.SourceSchema}.{_spec.SourceTable} was not found.");
                }
                var source = await ReadAsync(_source, _spec.SourceSchema, _spec.SourceTable, null);

                // The marker table outlives the transaction: its row tells whether a trigger ended it (EndTargetAsync).
                await ExecuteAsync(_target, "CREATE TABLE #mdbnavigator_copy (x int)", null);
                _targetTransaction = (SqlTransaction)await _target.BeginTransactionAsync(IsolationLevel.ReadCommitted, _ct);
                await ExecuteAsync(_target, "INSERT #mdbnavigator_copy VALUES (1); " + string.Concat(Enumerable.Repeat("BEGIN TRANSACTION; ", Transactions - 1)), _targetTransaction);

                var sameDatabase = await IsSameDatabaseAsync();
                var plan = await PlanAsync(source, sameDatabase);
                if (plan.Problem is not null)
                {
                    throw new InvalidScriptException(plan.Problem);
                }
                if (plan.CreateTable is not null)
                {
                    await ExecuteAsync(_target, plan.CreateTable, _targetTransaction);
                    await CheckTransactionAsync();
                }

                // ---- The rows ----
                await _onStarted(new TableCopyStarted { EstimatedRows = state.Rows > 0 ? state.Rows : null, SkippedColumns = plan.Skipped });
                try
                {
                    // A memory-optimized table is refused at SNAPSHOT (41332), and one SELECT of it is a snapshot by itself.
                    await WithProgressAsync(CopyRowsAsync(plan, atSnapshot: state.AllowsSnapshot && !state.IsMemoryOptimized));
                }
                catch (InvalidOperationException ex) when (Broken(ex) is null && !_ct.IsCancellationRequested && _targetTransaction is { Connection: null })
                {
                    // SqlBulkCopy refuses a transaction that is over ("not associated with the current connection or has been
                    // completed"), which is no fault of a value. What stayed, if anything, is told by the end of the copy.
                    throw new InvalidScriptException("The copy's transaction on the target server ended before its rows were written.", ex);
                }
                catch (Exception ex) when (Broken(ex) is null && !_ct.IsCancellationRequested && SqlServerTableCopySql.RowProblem(ex, plan.Writes) is { } problem)
                {
                    throw new InvalidScriptException(problem, ex);
                }
                if (plan.AddPrimaryKey is not null)
                {
                    // One index build instead of an index update for every row.
                    await WithProgressAsync(ExecuteAsync(_target, plan.AddPrimaryKey, _targetTransaction));
                    await CheckTransactionAsync();
                }

                // ---- Is it still what was planned? ----
                // From the catalogs as they are now. Nobody can change the target any more (the rows' lock), and nobody could
                // change the source while its SELECT ran, but both could change before. SQL Server's catalog has no snapshots, so
                // reading it together with the rows wouldn't help. READ UNCOMMITTED, because in the same database the new table's
                // own catalog rows, not committed yet, would block this for ever.
                await ExecuteAsync(_source, "SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED", null);
                var sourceNow = await ReadAsync(_source, _spec.SourceSchema, _spec.SourceTable, null);
                if (!plan.IsSame(plan.CreateTable is null ? await PlanAsync(sourceNow, sameDatabase) : await CreatePlanAsync(sourceNow, sameDatabase)))
                {
                    throw new InvalidScriptException("Someone changed the definition of one of the two tables during the copy. Try again.");
                }

                await SaveAsync();
                var notes = new List<string>(plan.Notes);
                // A policy that hides rows is itself hidden from most logins; only the catalog's count gives it away.
                if (source.Table.IsDefinitionHidden && _rows < state.Rows)
                {
                    notes.Add(SqlServerTableCopySql.FewerRowsNote(_rows, state.Rows));
                }
                if (!state.AllowsSnapshot && !state.IsMemoryOptimized && !state.ReadsCommittedSnapshot)
                {
                    notes.Add(SqlServerTableCopySql.NoSnapshotNote);
                }
                return new TableCopyResult { RowsCopied = _rows, SkippedColumns = plan.Skipped, Notes = notes };
            }

            private async Task<SqlServerCopyPlan> PlanAsync(SqlServerTableParts source, bool sameDatabase)
            {
                if (_spec.Mode == TableCopyMode.Create)
                {
                    // A CREATE or ALTER TABLE fires the database's own triggers.
                    _hasTriggers = await _target.ExecuteScalarAsync<int>(Command("SELECT COUNT(*) FROM sys.triggers WHERE parent_class = 0 AND is_disabled = 0", null, _targetTransaction)) > 0;
                    // Any kind of object blocks the name.
                    return await _target.ExecuteScalarAsync<int?>(Command(ObjectIdSql, new { schema = _spec.TargetSchema, table = _spec.TargetTable }, _targetTransaction)) is null
                        ? await CreatePlanAsync(source, sameDatabase)
                        : SqlServerCopyPlan.Refused($"Something named {TargetName} already exists in {_target.Database}. Choose another name, or add the rows to it if it is a table.");
                }

                var target = await _target.ExecuteScalarAsync<int?>(Command(TableIdSql, new { schema = _spec.TargetSchema, table = _spec.TargetTable }, _targetTransaction))
                    ?? throw new DatabaseObjectNotFoundException($"Table {TargetName} was not found in {_target.Database}.");
                // The request compares only names on one connection. This is the table itself, however it is reached.
                if (sameDatabase && target == await _source.ExecuteScalarAsync<int?>(Command(TableIdSql, new { schema = _spec.SourceSchema, table = _spec.SourceTable })))
                {
                    return SqlServerCopyPlan.Refused("A table can't be copied into itself.");
                }
                var parts = await ReadAsync(_target, _spec.TargetSchema, _spec.TargetTable, _targetTransaction);
                _hasTriggers = parts.InsertTriggers.Count > 0;
                return SqlServerTableCopySql.Append(source, parts, sameDatabase);
            }

            private async Task<SqlServerCopyPlan> CreatePlanAsync(SqlServerTableParts source, bool sameDatabase)
                => SqlServerTableCopySql.Create(source, _spec.TargetSchema, _spec.TargetTable, sameDatabase,
                    (await _target.QueryAsync<SqlServerUserType>(Command(TypesSql, null, _targetTransaction))).AsList());

            // An application lock belongs to one database of one server: the source can see the target's only when they are
            // the same database, whatever the two connections call it.
            private async Task<bool> IsSameDatabaseAsync()
            {
                var resource = $"MDBNavigator copy {Guid.NewGuid()}";
                await _target.ExecuteAsync(Command("EXEC sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 0", new { resource }, _targetTransaction));
                return await _source.ExecuteScalarAsync<int>(Command("SELECT APPLOCK_TEST('public', @resource, 'Exclusive', 'Session')", new { resource })) == 0;
            }

            // After everything that can fire a trigger, which may have undone the copy and begun as many transactions as there were.
            // Returns the row count of the command before it.
            private async Task<long> CheckTransactionAsync()
            {
                await using var command = new SqlCommand("SELECT ROWCOUNT_BIG(), @@TRANCOUNT, (SELECT COUNT(*) FROM #mdbnavigator_copy)", _target, _targetTransaction) { CommandTimeout = 0 };
                await using var reader = await command.ExecuteReaderAsync(_ct);
                await reader.ReadAsync(_ct);
                return reader.GetInt32(1) == Transactions && reader.GetInt32(2) == 1 ? reader.GetInt64(0)
                    : throw new InvalidScriptException($"A {Trigger} ended the copy's transaction.");
            }

            // One SELECT into one bulk insert. KeepIdentity and KeepNulls: the source's values, also where the target would
            // put its own number or default. CheckConstraints and FireTriggers: an existing table's rules hold for these rows
            // as for any others (a bulk insert skips both by default). TableLock: only for the new table, which nobody else
            // sees yet; with it SQL Server can log pages instead of rows.
            // No BatchSize: one statement, so triggers run once and @@ROWCOUNT counts every row.
            private async Task CopyRowsAsync(SqlServerCopyPlan plan, bool atSnapshot)
            {
                long? sent = null;
                var level = atSnapshot ? "SET TRANSACTION ISOLATION LEVEL SNAPSHOT; " : "";
                await using var command = new SqlCommand("SET NOCOUNT OFF; " + level + plan.Select, _source) { CommandTimeout = 0 };
                command.StatementCompleted += (_, e) => sent = e.RecordCount;
                // Disposing a reader reads the rest of the rows, so Stop cancels the SELECT too.
                await using var stop = _ct.Register(() => Cancel(command));
                await using (var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, _ct))
                {
                    var options = SqlBulkCopyOptions.KeepNulls | SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.FireTriggers
                        | (plan.WritesIdentity ? SqlBulkCopyOptions.KeepIdentity : 0)
                        | (plan.CreateTable is not null ? SqlBulkCopyOptions.TableLock : 0);
                    using var bulk = new SqlBulkCopy(_target, options, _targetTransaction)
                    {
                        DestinationTableName = Qualified(_spec.TargetSchema, _spec.TargetTable),
                        // Long values in pieces, not whole.
                        EnableStreaming = true,
                        // A big copy takes as long as it takes; the user has Stop.
                        BulkCopyTimeout = 0,
                        NotifyAfter = NotifyAfterRows
                    };
                    bulk.SqlRowsCopied += (_, e) => Volatile.Write(ref _rows, e.RowsCopied);
                    for (var i = 0; i < plan.Writes.Count; i++)
                    {
                        // After the check column. SqlBulkCopy takes off the outer brackets and compares the name exactly; unlike SQL
                        // Server it doesn't want a ] inside doubled.
                        bulk.ColumnMappings.Add(i + 1, $"[{plan.Writes[i].Target}]");
                    }
                    await bulk.WriteToServerAsync(reader, _ct);
                    Volatile.Write(ref _rows, bulk.RowsCopied64);
                }

                // The next command after the bulk insert, or the count is another's.
                var inserted = await CheckTransactionAsync();
                if (SqlServerTableCopySql.CountProblem(sent, _rows, inserted) is { } problem)
                {
                    throw new InvalidScriptException(problem);
                }
            }

            private static void Cancel(SqlCommand command)
            {
                try
                {
                    command.Cancel();
                }
                catch (Exception)
                {
                    // The connection broke at the same moment: the copy ends by that.
                }
            }

            private async Task WithProgressAsync(Task work)
            {
                while (await Task.WhenAny(work, Task.Delay(ProgressInterval)) != work)
                {
                    // Not after Stop: the answer may be on its way already.
                    if (!_ct.IsCancellationRequested)
                    {
                        await _onProgress(Volatile.Read(ref _rows));
                    }
                }
                await work;
            }

            // Not cancellable, and not with SqlTransaction.Commit, which gives up after the connect timeout: both would leave
            // it open whether the copy was saved.
            private async Task SaveAsync()
            {
                _ct.ThrowIfCancellationRequested();
                if (Interlocked.CompareExchange(ref _state, Saving, Copying) != Copying)
                {
                    throw new OperationCanceledException(_ct);
                }
                try
                {
                    await using var command = new SqlCommand("WHILE @@TRANCOUNT > 0 COMMIT TRANSACTION", _target, _targetTransaction) { CommandTimeout = 0 };
                    await command.ExecuteNonQueryAsync(CancellationToken.None);
                }
                catch (Exception ex) when (Broken(ex) is not null || ex is not SqlException)
                {
                    throw new ChangesKeptException($"The connection to the target server broke while the copy was being saved, so it isn't known whether it was. Look at {TargetName} in {_target.Database}: "
                        + (_spec.Mode == TableCopyMode.Create ? "if the table is there, it is complete." : $"either all {_rows} rows were added, or none."), ex);
                }
            }

            // ---- The end ----

            // Rolls back. Returns what the user must be told when rows stayed all the same, or null.
            private async Task<string?> EndTargetAsync(Exception failure)
            {
                if (_targetTransaction is null)
                {
                    return null;
                }
                var endedInTrigger = false;
                try
                {
                    if (failure is ChangesKeptException)
                    {
                        return null;
                    }
                    if (Broken(failure) == _target)
                    {
                        // The server ends a broken session itself, and rolls back what no trigger has committed.
                        return _hasTriggers ? NotKnown("The connection to the target server broke") : null;
                    }
                    try
                    {
                        // Null when SqlClient knows that the transaction is gone.
                        await using var rollback = new SqlCommand("IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION", _target,
                            _targetTransaction.Connection is null ? null : _targetTransaction) { CommandTimeout = 0 };
                        await rollback.ExecuteNonQueryAsync(CancellationToken.None);
                    }
                    catch (SqlException ex) when (Broken(ex) is null)
                    {
                        // "The server failed to resume the transaction" (3971): a trigger has ended it. SqlClient has to be told
                        // (Dispose) before it sends anything else.
                        endedInTrigger = true;
                    }
                    _targetTransaction.Dispose();
                    // The marker's row was written inside the transaction, so it is there exactly when that was committed.
                    await using var marker = new SqlCommand("SELECT COUNT(*) FROM #mdbnavigator_copy", _target);
                    return (int)(await marker.ExecuteScalarAsync(CancellationToken.None))! > 0
                        ? $"A {Trigger} saved {Written} before the copy was checked. Look at {TargetName} before you go on."
                        : null;
                }
                catch (Exception)
                {
                    // Without a trigger nothing can have been committed, and this connection is never used again (below).
                    return endedInTrigger ? NotKnown("The copy's transaction ended")
                        : _hasTriggers ? NotKnown("The connection to the target server broke")
                        : null;
                }
                finally
                {
                    SqlConnection.ClearPool(_target);
                }
            }

            private string NotKnown(string what)
                => $"{what}, and it isn't known whether a {Trigger} saved {Written} before that. Look at {TargetName} before you go on.";

            // The pool never resets the isolation level, so the next request on this connection would have the copy's.
            private async Task EndSourceAsync()
            {
                try
                {
                    if (_source.State == ConnectionState.Open)
                    {
                        await using var command = new SqlCommand("SET TRANSACTION ISOLATION LEVEL READ COMMITTED", _source);
                        await command.ExecuteNonQueryAsync(CancellationToken.None);
                    }
                }
                catch (Exception)
                {
                    SqlConnection.ClearPool(_source);
                }
            }

            // ---- Errors ----

            // The connection that broke, or null. Right after the error it may still call itself open; the error's class says it too
            // (20 and more end a connection), and its id whose it was (the connection's own id may be gone by then).
            private SqlConnection? Broken(Exception ex)
                => ex is SqlException { Class: >= 20 } error ? error.ClientConnectionId == _sourceId ? _source : _target
                    : _source.State != ConnectionState.Open ? _source
                    : _target.State != ConnectionState.Open ? _target
                    : null;

            // SqlClient's text doesn't say which of the two connections broke.
            private Exception Explained(Exception ex)
                => ex is ChangesKeptException or OperationCanceledException || Broken(ex) is not { } broken ? ex
                    : new InvalidScriptException($"The connection to the {(broken == _source ? "source" : "target")} server broke during the copy. {ex.Message}", ex);

            // ---- Commands ----

            private Task<SqlServerTableParts> ReadAsync(SqlConnection connection, string schema, string table, SqlTransaction? transaction)
                => SqlServerScriptGenerator.ReadTableAsync(connection, schema, table, _ct, transaction, timeout: 0);

            private async Task ExecuteAsync(SqlConnection connection, string sql, SqlTransaction? transaction)
            {
                await using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 0 };
                await command.ExecuteNonQueryAsync(_ct);
            }

            private CommandDefinition Command(string sql, object? parameters = null, SqlTransaction? transaction = null)
                => SqlServerCommands.Command(sql, parameters, _ct, transaction, timeout: 0);
        }

        private const string TableIdSql =
            "SELECT t.object_id FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = @schema AND t.name = @table;";

        private const string ObjectIdSql =
            "SELECT o.object_id FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id WHERE s.name = @schema AND o.name = @table;";

        // One row, also when there is no such table. Rows: the catalog's count, close but not exact.
        private const string StateSql = @"
SELECT x.TableId, ISNULL(x.IsMemoryOptimized, 0) AS IsMemoryOptimized, CAST(CASE WHEN d.snapshot_isolation_state = 1 THEN 1 ELSE 0 END AS bit) AS AllowsSnapshot,
       d.is_read_committed_snapshot_on AS ReadsCommittedSnapshot,
       ISNULL((SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = x.TableId AND p.index_id IN (0, 1)), 0) AS Rows
FROM sys.databases d
LEFT JOIN (SELECT t.object_id AS TableId, t.is_memory_optimized AS IsMemoryOptimized
           FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = @schema AND t.name = @table) AS x ON 1 = 1
WHERE d.database_id = DB_ID();";

        private const string TypesSql = @"
SELECT s.name AS [Schema], t.name AS Name, CASE WHEN t.is_assembly_type = 1 THEN NULL ELSE TYPE_NAME(t.system_type_id) END AS BaseTypeName,
       t.max_length AS MaxLength, t.precision AS Precision, t.scale AS Scale, t.collation_name AS Collation
FROM sys.types t JOIN sys.schemas s ON s.schema_id = t.schema_id
WHERE t.is_user_defined = 1 AND t.is_table_type = 0;";

        private sealed class SourceState
        {
            public int? TableId { get; init; }
            public bool IsMemoryOptimized { get; init; }
            public bool AllowsSnapshot { get; init; }
            public bool ReadsCommittedSnapshot { get; init; }
            public long Rows { get; init; }
        }
    }
}
