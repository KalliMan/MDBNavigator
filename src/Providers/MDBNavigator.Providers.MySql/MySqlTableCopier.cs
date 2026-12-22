using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MySqlConnector;
using System.Data;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // Copies a table from another MySQL or MariaDB database into this client's, as SqlServerTableCopier does for SQL Server. The rows
    // go through this process: one SELECT, and INSERT statements of about 1 MB (MySqlRowWriter), never more rows in memory than one
    // statement has. What is made and what may be copied is worked out first (MySqlTableCopySql).
    // - A new table is filled under a temporary name and renamed at the end (MySqlNewTable). An existing one gets all rows in one
    //   transaction. Nothing here drops, empties or changes a table that exists.
    // - The source only gets SELECTs, in a read-only transaction with a snapshot.
    internal sealed class MySqlTableCopier : ITableCopier
    {
        // How long a stopped copy may take to end before the user gets the answer. The driver ends a statement with KILL QUERY, and after
        // 2 seconds without an answer it closes the connection; dropping the new table comes on top. Longer means a network that
        // doesn't answer. What is left then can only undo.
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        // A ROLLBACK takes as long as the inserts did, and nothing can stop it or change what it leaves.
        private static readonly TimeSpan RollbackPatience = TimeSpan.FromSeconds(3);

        // The COMMIT of a big copy writes all of it to the binary log. A field, so that a test can shorten it.
        internal static int CommitSeconds = 300;

        // The server ends a session that isn't read, or sends nothing, for a time (net_write_timeout is a minute); one side of a copy
        // waits while the other works.
        private const int IdleSeconds = 28800;

        // ER_WARNING_NOT_COMPLETE_ROLLBACK, as in MySqlTableEditor.
        private const int NotCompleteRollback = 1196;

        // MariaDB's ER_CHECKREAD, "Record has changed since last read": with innodb_snapshot_isolation (on by default since 11.6) the
        // server undoes the transaction with it.
        private const int RecordChanged = 1020;
        private const int SyntaxError = 1064;

        // What a copy is doing, for Stop (Copy._state).
        private const int Copying = 0;
        private const int Saving = 1;
        private const int GivenUp = 2;

        private readonly MySqlClient _client;

        public MySqlTableCopier(MySqlClient client) => _client = client;

        public async Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
        {
            if (source is not MySqlClient mySqlSource)
            {
                throw new InvalidScriptException("Copying between different database types is not supported yet.");
            }
            CheckSchema(mySqlSource, spec.SourceSchema);
            CheckSchema(_client, spec.TargetSchema);

            var copy = new Copy(_client, mySqlSource, spec, onStarted, onProgress, ct);
            var work = Task.Run(copy.RunAsync, CancellationToken.None);
            // Not while the copy is being saved: that has its own time limit, and only its end says what became of it.
            if (await Task.WhenAny(work, PatienceEndsAsync(ct)) != work && copy.TryLeave())
            {
                // Both connections stay with it until it ends.
                _client.DisposeAfter(work);
                mySqlSource.DisposeAfter(work);
                throw copy.LeftBehind is { } message ? new ChangesKeptException(message, new OperationCanceledException(ct)) : new OperationCanceledException(ct);
            }
            return await work;
        }

        // The schema is the connection's database, as for scripts and Edit Data.
        private static void CheckSchema(MySqlClient client, string schema)
        {
            if (!string.Equals(schema, client.Connection.Database, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidScriptException("For MySQL and MariaDB the schema is the database: the two must be the same.");
            }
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
            private readonly MySqlClient _targetClient;
            private readonly MySqlClient _sourceClient;
            private readonly MySqlConnection _target;
            private readonly MySqlConnection _source;
            private readonly TableCopySpec _spec;
            private readonly Func<TableCopyStarted, Task> _onStarted;
            private readonly Func<long, Task> _onProgress;
            private readonly CancellationToken _ct;
            private int _state = Copying;
            // Set before its CREATE TABLE is sent.
            private volatile MySqlNewTable? _newTable;
            private bool _inTransaction;
            // The server answered the COMMIT with an error.
            private bool _isCommitRefused;
            private long _rows;
            // What a copy says when nobody saw its rows being undone, for an existing table that has triggers or can have them.
            private volatile string? _triggerWarning;
            private volatile MySqlRowWriter? _writer;

            public Copy(MySqlClient target, MySqlClient source, TableCopySpec spec, Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct)
            {
                _targetClient = target;
                _sourceClient = source;
                _target = target.Connection;
                _source = source.Connection;
                _spec = spec;
                _onStarted = onStarted;
                _onProgress = onProgress;
                _ct = ct;
            }

            public bool TryLeave() => Interlocked.CompareExchange(ref _state, GivenUp, Copying) == Copying;

            // For a copy that is left to end by itself: what the user must know, or null.
            public string? LeftBehind => _newTable is { } table
                ? $"The copy was stopped, but the server hasn't ended it yet. If the unfinished table {table.TemporaryName} is still in {_target.Database} later, you can drop it."
                : MayHaveStayed;

            // Rows that were sent may have run triggers, and what those wrote to a table without transactions stays.
            private string? MayHaveStayed => _writer is { HasSent: true } ? _triggerWarning : null;

            public async Task<TableCopyResult> RunAsync()
            {
                try
                {
                    var result = await (_spec.Mode == TableCopyMode.Create ? CreateAsync() : AppendAsync());
                    await EndSourceAsync();
                    return result;
                }
                catch (Exception ex)
                {
                    // Which connection broke is asked before anything else is sent.
                    var failure = Explained(ex);
                    await EndSourceAsync();
                    if (await UndoAsync(ex) is { } kept)
                    {
                        // Without the server's text, a stop has nothing to say but what stayed.
                        throw new ChangesKeptException(ex is OperationCanceledException || _ct.IsCancellationRequested ? kept : $"{Sentence(Described(failure))} {kept}", ex);
                    }
                    ExceptionDispatchInfo.Throw(failure);
                    throw;
                }
            }

            // ---- A new table ----

            private async Task<TableCopyResult> CreateAsync()
            {
                // Not opened for its virtual columns: the new table works those out itself.
                var source = await OpenSourceAsync(readsVirtualColumns: false);

                await ExecuteAsync(_target, _targetClient.Server.AllRowsSql, 0);
                await ExecuteAsync(_target, $"SET SESSION sql_mode = '{MySqlTableCopySql.CreateSqlMode}', time_zone = '+00:00', autocommit = 1, {TargetSessionSql}", 0);
                var session = await _target.QuerySingleAsync<SessionRow>(Command(SessionSql));
                if (!session.ExplicitTimestamps)
                {
                    // Off, a "timestamp NOT NULL" gets a default and ON UPDATE that the source doesn't have. The server may refuse this to
                    // the user (MySQL); then the copy fails with its words.
                    await ExecuteAsync(_target, "SET SESSION explicit_defaults_for_timestamp = 1", 0);
                }
                var newTable = new MySqlNewTable(_target, _targetClient.Connections, _spec.TargetTable);
                await newTable.CheckAsync(_ct);

                var collations = (await _target.QueryAsync<string>(Command($"SELECT {(_targetClient.Server.IsMariaDb ? "FULL_COLLATION_NAME" : "COLLATION_NAME")} FROM information_schema.COLLATION_CHARACTER_SET_APPLICABILITY")))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var plan = MySqlTableCopySql.Create(source, _targetClient.Server, collations, await IsSameDatabaseAsync());

                await _onStarted(new TableCopyStarted { EstimatedRows = Estimate(source), SkippedColumns = plan.Skipped });
                _newTable = newTable;
                try
                {
                    await newTable.CreateAsync(plan.CreateTable!(newTable.TemporaryName), _ct);
                }
                catch (MySqlException ex) when (IsAboutAnExpression(ex) && WithExpressions(source) is { Length: > 0 } columns && !_ct.IsCancellationRequested)
                {
                    // An expression that the other server doesn't know. Its words name no column.
                    throw new InvalidScriptException($"The target server doesn't take the definition of the new table. It may be an expression of {columns}, which it reads differently. {Described(ex)}", ex);
                }
                // No transaction: nobody looks at the table before it has its name, dropping it undoes everything at once, and a
                // server with a limit for a transaction's size takes a big table too.
                var notes = await CopyRowsAsync(source, plan, newTable.TemporaryName, session.MaxAllowedPacket);

                BeginSaving();
                if (!await newTable.PublishAsync())
                {
                    throw new InvalidScriptException($"Something named {_spec.TargetTable} was made in {_target.Database} during the copy. Choose another name.");
                }
                _newTable = null;
                return new TableCopyResult { RowsCopied = _rows, SkippedColumns = plan.Skipped, Notes = notes };
            }

            // ---- An existing table ----

            private async Task<TableCopyResult> AppendAsync()
            {
                var source = await OpenSourceAsync(readsVirtualColumns: true);

                await ExecuteAsync(_target, _targetClient.Server.AllRowsSql, 0);
                var session = await _target.QuerySingleAsync<SessionRow>(Command(SessionSql));
                await ExecuteAsync(_target, $"SET SESSION sql_mode = '{MySqlTableCopySql.AppendSqlMode(session.SqlMode).Replace("'", "''")}', {TargetSessionSql}, foreign_key_checks = 1, unique_checks = 1"
                    + (_targetClient.Server.IsMariaDb ? ", check_constraint_checks = 1" : ""), 0);
                await ExecuteAsync(_target, "START TRANSACTION", 0);
                _inTransaction = true;
                var target = await ReadTableAsync(_target, _targetClient.Server, _spec.TargetTable, isSource: false)
                    ?? throw new DatabaseObjectNotFoundException($"Table {_spec.TargetTable} was not found in {_target.Database}.");
                // The request compares only names on one connection. This is the table itself, however it is reached.
                if (await IsSameDatabaseAsync() && string.Equals(_spec.SourceTable, _spec.TargetTable, session.LowerCaseNames == 0 ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidScriptException("A table can't be copied into itself.");
                }
                var plan = MySqlTableCopySql.Append(source, target);
                if (target.Triggers.Count > 0 || target.HidesTriggers)
                {
                    _triggerWarning = $"No rows were added to {_spec.TargetTable}, but {(target.Triggers.Count > 0 ? "" : "if it has triggers, ")}"
                        + $"{(target.Triggers.Count > 0 ? "its triggers" : "they")} may have written to a table that can't undo changes.";
                }

                await _onStarted(new TableCopyStarted { EstimatedRows = Estimate(source), SkippedColumns = plan.Skipped });
                if (plan.InUtc)
                {
                    await ExecuteAsync(_target, $"SET {MySqlTableCopySql.NowVariable} = CAST(NOW(6) AS CHAR)", 0);
                    await ExecuteAsync(_target, "SET SESSION time_zone = '+00:00'", 0);
                }
                var notes = await CopyRowsAsync(source, plan, _spec.TargetTable, session.MaxAllowedPacket);

                BeginSaving();
                try
                {
                    await ExecuteAsync(_target, "COMMIT", CommitSeconds, CancellationToken.None);
                }
                catch (Exception ex) when (!MySqlTableEditor.IsRefusal(ex))
                {
                    _inTransaction = false;
                    throw new ChangesKeptException($"The target server didn't confirm that it saved the copy, so it isn't known whether it did. Look at {_spec.TargetTable} in {_target.Database}: "
                        + string.Create(CultureInfo.InvariantCulture, $"either all {_rows} rows were added, or none."), ex);
                }
                catch (Exception)
                {
                    // Refused (read_only, say): nothing was saved, but the server may have undone the transaction by itself, before the
                    // ROLLBACK that would tell what stays.
                    _isCommitRefused = true;
                    throw;
                }
                _inTransaction = false;
                return new TableCopyResult { RowsCopied = _rows, SkippedColumns = plan.Skipped, Notes = notes };
            }

            // The last moment to stop.
            private void BeginSaving()
            {
                _ct.ThrowIfCancellationRequested();
                if (Interlocked.CompareExchange(ref _state, Saving, Copying) != Copying)
                {
                    throw new OperationCanceledException(_ct);
                }
            }

            // ---- The rows ----

            // Returns the plan's notes and those that the values call for.
            private async Task<IReadOnlyList<string>> CopyRowsAsync(MySqlCopyTable source, MySqlCopyPlan plan, string table, long targetPacket)
            {
                var computed = plan.Computed is { Count: > 0 } names ? new MySqlComputedColumns(names, plan.AreShortNamesSure, _target.Database, table) : null;
                var listed = await MySqlRowWriter.PrepareAsync(_target, computed is not null, _ct);
                var writer = new MySqlRowWriter(_target, Quote(table), plan.Writes.Select(write => Quote(write.Target)).Concat(plan.Fills.Select(fill => Quote(fill.Target))), targetPacket, listed, _targetClient.Server.IsMariaDb, computed);
                _writer = writer;
                var sourcePacket = Convert.ToInt64(await _source.ExecuteScalarAsync(Command("SELECT @@SESSION.max_allowed_packet")), CultureInfo.InvariantCulture);
                var maxRow = Math.Min(MySqlTableCopySql.MaxRowBytes, Math.Min(sourcePacket, targetPacket)) - 1024;
                var unsafeJson = new SortedSet<string>(StringComparer.Ordinal);

                await using var command = new MySqlCommand(MySqlTableCopySql.Select(plan, source.Name, maxRow), _source) { CommandTimeout = 0 };
                var reader = await command.ExecuteReaderAsync(_ct);
                var isRead = false;
                try
                {
                    var shown = 0L;
                    while (await reader.ReadAsync(_ct))
                    {
                        _rows++;
                        if (reader.GetInt64(plan.Writes.Count) is var size && size > maxRow)
                        {
                            throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                                $"Row {_rows} is too long: its values have {size:N0} bytes, and the copy takes at most {maxRow:N0} in a row (the smaller max_allowed_packet of the two servers, at most 32 MB)."));
                        }
                        writer.BeginRow();
                        for (var i = 0; i < plan.Writes.Count; i++)
                        {
                            var write = plan.Writes[i];
                            if (reader.IsDBNull(i))
                            {
                                // The server gives NULL for a value that it can't send (MariaDB's CAST past max_allowed_packet), with only a
                                // warning: from a column without NULL it is never a value.
                                if (write.IsNotNull)
                                {
                                    throw new InvalidScriptException($"The server gave no value for {Quote(write.Source)} in row {_rows.ToString(CultureInfo.InvariantCulture)} of the source, whose column doesn't allow NULL, so the value can't be copied.");
                                }
                                // Not left to the server: MariaDB takes a NULL for a timestamp as "now", and both take one for an auto-increment
                                // column as "the next number".
                                if (write.RefusesNull)
                                {
                                    throw new InvalidScriptException($"The target's column {Quote(write.Target)} doesn't allow NULL, and row {_rows.ToString(CultureInfo.InvariantCulture)} of the source has one there.");
                                }
                                writer.Null();
                                continue;
                            }
                            switch (write.Form)
                            {
                                case MySqlValueForm.Number:
                                    var number = reader.GetString(i);
                                    if (write.IsEnumNumber && number == "0")
                                    {
                                        throw new InvalidScriptException($"Row {_rows.ToString(CultureInfo.InvariantCulture)} has a value in the enum column {Quote(write.Source)} that is none of its members (saved without strict mode), and the server doesn't take that again.");
                                    }
                                    writer.Value(number);
                                    break;
                                case MySqlValueForm.Text:
                                    writer.Text(reader.GetString(i));
                                    break;
                                case MySqlValueForm.Double:
                                    writer.Double(reader.GetDouble(i));
                                    break;
                                case MySqlValueForm.Timestamp:
                                    writer.Text(MySqlTableCopySql.UtcText(reader.GetString(i)));
                                    break;
                                default:
                                    var bytes = reader.GetFieldValue<byte[]>(i);
                                    // MySQL gives an empty text for a json whose text is longer than max_allowed_packet. JSON_STORAGE_SIZE can't
                                    // tell: numbers are shorter there.
                                    if (write.IsJsonText && bytes.Length == 0)
                                    {
                                        throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                                            $"Row {_rows} is too long: the text of the json in {Quote(write.Source)} has more bytes than the source server's max_allowed_packet ({sourcePacket:N0})."));
                                    }
                                    if (write.IsMySqlJson && !unsafeJson.Contains(write.Source) && MySqlTableCopySql.HasUnsafeNumber(bytes))
                                    {
                                        unsafeJson.Add(write.Source);
                                    }
                                    writer.Bytes(bytes, write.CharacterSet);
                                    break;
                            }
                        }
                        foreach (var (_, value) in plan.Fills)
                        {
                            writer.Value(value);
                        }
                        await writer.EndRowAsync(_ct);
                        if (writer.Written > shown)
                        {
                            shown = writer.Written;
                            await _onProgress(shown);
                        }
                    }
                    isRead = true;
                }
                finally
                {
                    await CloseAsync(command, reader, isRead);
                }
                await writer.FlushAsync(_ct);
                await _onProgress(writer.Written);
                return unsafeJson.Count == 0 ? plan.Notes : [.. plan.Notes, MySqlTableCopySql.UnsafeJsonNote(unsafeJson)];
            }

            // Disposing a reader reads the rest of the rows, so after a stop or an error the SELECT is ended first.
            private async Task CloseAsync(MySqlCommand command, MySqlDataReader reader, bool isRead)
            {
                if (isRead)
                {
                    await reader.DisposeAsync();
                    return;
                }
                var closing = Task.Run(async () =>
                {
                    try
                    {
                        // KILL QUERY over a second connection.
                        command.Cancel();
                        await reader.DisposeAsync();
                    }
                    catch (Exception)
                    {
                        // What went wrong first is what the user learns.
                    }
                });
                if (await Task.WhenAny(closing, Task.Delay(RollbackPatience)) != closing)
                {
                    _sourceClient.DisposeAfter(closing);
                }
            }

            // ---- The end ----

            // Returns what the user must be told when something stayed, or null.
            private async Task<string?> UndoAsync(Exception failure)
            {
                if (failure is ChangesKeptException)
                {
                    return null;
                }
                if (_newTable is { } table)
                {
                    return await table.DropAsync() switch
                    {
                        MySqlNewTable.Dropped.Unknown => table.NotRemoved,
                        // It was there, so someone else took it away, with the rows in it.
                        MySqlNewTable.Dropped.WasGone when table.IsMade => table.TakenAway,
                        _ => null
                    };
                }
                if (!_inTransaction)
                {
                    return null;
                }
                if (_target.State != ConnectionState.Open)
                {
                    // A lost session is rolled back by the server, but nobody sees whether all of it.
                    return MayHaveStayed;
                }
                var notAllUndone = false;
                void Listen(object sender, MySqlInfoMessageEventArgs e) => notAllUndone |= e.Errors.Any(error => (int)error.ErrorCode == NotCompleteRollback);
                _target.InfoMessage += Listen;
                var rollback = RollbackAsync();
                if (await Task.WhenAny(rollback, Task.Delay(RollbackPatience)) != rollback)
                {
                    _targetClient.DisposeAfter(rollback);
                    return MayHaveStayed;
                }
                _target.InfoMessage -= Listen;
                if (notAllUndone)
                {
                    return $"No rows were added to {_spec.TargetTable}, but a trigger also wrote to a table that can't roll back, and what it wrote there stays.";
                }
                return await rollback && !_isCommitRefused && !EndedTheTransaction(failure) ? null : MayHaveStayed;
            }

            // After these the server may have undone the whole transaction itself. Its warning 1196 then comes with the error, where
            // the driver doesn't show it, and the ROLLBACK has none.
            private static bool EndedTheTransaction(Exception failure)
                => (failure as MySqlException ?? failure.InnerException as MySqlException) is { } server
                    && (server.ErrorCode is MySqlErrorCode.LockDeadlock or MySqlErrorCode.LockWaitTimeout or MySqlErrorCode.LockTableFull || server.Number == RecordChanged);

            // False when the server didn't answer.
            private async Task<bool> RollbackAsync()
            {
                try
                {
                    await ExecuteAsync(_target, "ROLLBACK", 0, CancellationToken.None);
                    return true;
                }
                catch (Exception)
                {
                    // The connection is lost, and with it the transaction.
                    await MySqlConnection.ClearPoolAsync(_target);
                    return false;
                }
            }

            // Now, and not when the pool resets the connection: the snapshot keeps old rows alive, and the source table can't be altered.
            private async Task EndSourceAsync()
            {
                try
                {
                    if (_source.State == ConnectionState.Open && !_sourceClient.IsBusy)
                    {
                        await ExecuteAsync(_source, "ROLLBACK", 5, CancellationToken.None);
                    }
                }
                catch (Exception)
                {
                    await MySqlConnection.ClearPoolAsync(_source);
                }
            }

            // ---- Errors ----

            // What a server says for SQL that it doesn't know: a syntax error, an unknown function or one that it doesn't allow there.
            private static bool IsAboutAnExpression(MySqlException ex) => ex.Number is 1064 or 1305 or 1582 or 1901 or 3102 or 3763 or 3770 or 3771 or 3772;

            private static string WithExpressions(MySqlCopyTable source) => string.Join(", ", source.Columns
                .Where(column => column.Definition.Generated is not null || column.Definition.Default?.Contains('(') == true && !column.Definition.Default.StartsWith("current_timestamp", StringComparison.OrdinalIgnoreCase))
                .Select(column => Quote(column.Name)));

            // The driver's text doesn't say which of the two connections broke.
            private Exception Explained(Exception ex)
            {
                if (ex is ChangesKeptException or OperationCanceledException or InvalidScriptException or DatabaseObjectNotFoundException)
                {
                    return ex;
                }
                var broken = _source.State != ConnectionState.Open ? "source" : _target.State != ConnectionState.Open ? "target" : null;
                return broken is null ? ex : new InvalidScriptException($"The connection to the {broken} server broke during the copy.", ex);
            }

            private static string Described(Exception ex) => new MySqlErrorDescriber().Describe(ex);

            private static string Sentence(string text) => text.EndsWith('.') ? text : text + ".";

            // ---- The catalogs ----

            private static long? Estimate(MySqlCopyTable source) => source.Info.Rows is > 0 and var rows ? rows : null;

            // The source in one snapshot. Reading the table first (no rows) also keeps its definition as it is until the transaction ends.
            // The definition is read in UTC and an empty mode (SHOW CREATE TABLE writes a timestamp's default in the session's zone,
            // and leaves things out in some modes), the rows as clients see them: in the zone and mode the session had, so that a
            // virtual column gives the value they get.
            private async Task<MySqlCopyTable> OpenSourceAsync(bool readsVirtualColumns)
            {
                await ExecuteAsync(_source, _sourceClient.Server.AllRowsSql, 0);
                var session = await _source.QuerySingleAsync<SessionRow>(Command(SessionSql));
                await ExecuteAsync(_source, $"SET SESSION sql_mode = '{MySqlTableCopySql.SourceSqlMode}', time_zone = '+00:00', lock_wait_timeout = 50, net_write_timeout = {IdleSeconds}, wait_timeout = {IdleSeconds}", 0);
                await ExecuteAsync(_source, "SET TRANSACTION ISOLATION LEVEL REPEATABLE READ", 0);
                await ExecuteAsync(_source, "START TRANSACTION WITH CONSISTENT SNAPSHOT, READ ONLY", 0);
                var rowMode = MySqlTableCopySql.RowSqlMode(session.SqlMode).Replace("'", "''");
                if (readsVirtualColumns)
                {
                    await OpenVirtualColumnsAsync(rowMode);
                }
                var table = await ReadTableAsync(_source, _sourceClient.Server, _spec.SourceTable, isSource: true)
                    ?? throw new DatabaseObjectNotFoundException($"Table {_spec.SourceTable} was not found.");
                await ExecuteAsync(_source, $"SET SESSION sql_mode = '{rowMode}', time_zone = '{session.TimeZone.Replace("'", "''")}'", 0);
                return table;
            }

            // Both servers settle parts of a virtual column (an unsigned subtraction; MySQL also the zero dates of str_to_date) with the
            // sql_mode of the session that opens the table, and keep the opened table for later statements. So it is opened in the
            // mode that the rows are read in, before SHOW CREATE TABLE needs an empty one. Only for an append from a table with
            // virtual columns: MySQL also parses the table's expressions in that mode. Under NO_BACKSLASH_ESCAPES it can't parse
            // some, and reads a backslash in others as two, which a new table must not get as its definition.
            private async Task OpenVirtualColumnsAsync(string rowMode)
            {
                var name = "X'" + Convert.ToHexString(Encoding.UTF8.GetBytes(_spec.SourceTable)) + "'";
                if (await _source.ExecuteScalarAsync<long>(Command($"SELECT COUNT(*) FROM information_schema.COLUMNS "
                    + $"WHERE TABLE_SCHEMA = DATABASE() AND CAST(TABLE_NAME AS BINARY) = {name} AND EXTRA LIKE '%VIRTUAL GENERATED%'")) == 0)
                {
                    return;
                }
                await ExecuteAsync(_source, $"SET SESSION sql_mode = '{rowMode}'", 0);
                try
                {
                    await ExecuteAsync(_source, $"SELECT 1 FROM {Quote(_spec.SourceTable)} LIMIT 0", 0);
                }
                catch (MySqlException ex) when (ex.Number == SyntaxError)
                {
                    throw new InvalidScriptException($"The source server can't read the table {_spec.SourceTable} in the sql_mode that it gives a new session: "
                        + "it finds a syntax error in an expression of the table (a text with a quote under NO_BACKSLASH_ESCAPES, say). "
                        + "Other clients of that server can't read the table either.", ex);
                }
                await ExecuteAsync(_source, $"SET SESSION sql_mode = '{MySqlTableCopySql.SourceSqlMode}'", 0);
            }

            // For both. lock_wait_timeout: for another session's ALTER TABLE the server would wait a day or a year. lc_messages: the
            // words of a warning say which column it is about (MySqlRowWriter).
            private static readonly string TargetSessionSql = string.Create(CultureInfo.InvariantCulture, $"lock_wait_timeout = 50, wait_timeout = {IdleSeconds}, lc_messages = 'en_US'");

            private const string SessionSql = "SELECT @@SESSION.sql_mode AS SqlMode, CAST(@@SESSION.max_allowed_packet AS SIGNED) AS MaxAllowedPacket, "
                + "@@SESSION.explicit_defaults_for_timestamp AS ExplicitTimestamps, @@lower_case_table_names AS LowerCaseNames, @@SESSION.time_zone AS TimeZone";

            private sealed class SessionRow
            {
                public string SqlMode { get; init; } = "";
                public long MaxAllowedPacket { get; init; }
                public bool ExplicitTimestamps { get; init; }
                public int LowerCaseNames { get; init; }
                public string TimeZone { get; init; } = "";
            }

            // As MySqlTableEditor.CatalogSql: the name as bytes, only base tables.
            private async Task<MySqlCopyTable?> ReadTableAsync(MySqlConnection connection, MySqlServerInfo server, string table, bool isSource)
            {
                var name = "X'" + Convert.ToHexString(Encoding.UTF8.GetBytes(table)) + "'";
                var info = await connection.QuerySingleOrDefaultAsync<MySqlCopyTableRow>(Command($@"
SELECT t.ENGINE AS Engine, e.TRANSACTIONS AS Transactions, CAST(t.TABLE_ROWS AS SIGNED) AS `Rows`, t.TABLE_COLLATION AS Collation
FROM information_schema.TABLES t
LEFT JOIN information_schema.ENGINES e ON e.ENGINE = t.ENGINE
WHERE t.TABLE_SCHEMA = DATABASE() AND CAST(t.TABLE_NAME AS BINARY) = {name} AND t.TABLE_TYPE IN ('BASE TABLE', 'SYSTEM VERSIONED')"));
                if (info is null)
                {
                    return null;
                }
                await ExecuteAsync(connection, $"SELECT 1 FROM {Quote(table)} LIMIT 0", 0);

                var text = await ShowCreateAsync(connection, table, isSource);
                MySqlTableDefinition definition;
                try
                {
                    definition = MySqlTableDefinition.Parse(text);
                }
                catch (FormatException ex)
                {
                    throw new InvalidScriptException($"The app can't read the definition of the table {table}.", ex);
                }
                var columns = await connection.QueryAsync<MySqlEditColumnRow>(Command($@"
SELECT COLUMN_NAME AS Name, DATA_TYPE AS DataType, COLUMN_TYPE AS ColumnType, CHARACTER_SET_NAME AS CharacterSet, COLLATION_NAME AS Collation,
       IS_NULLABLE = 'YES' AS IsNullable, COLUMN_DEFAULT AS ColumnDefault, EXTRA AS Extra,
       CAST(NUMERIC_SCALE AS SIGNED) AS NumericScale, CAST(DATETIME_PRECISION AS SIGNED) AS DateTimePrecision,
       CAST(CHARACTER_MAXIMUM_LENGTH AS SIGNED) AS MaxLength, CAST(CHARACTER_OCTET_LENGTH AS SIGNED) AS OctetLength
FROM information_schema.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND CAST(TABLE_NAME AS BINARY) = {name}
ORDER BY ORDINAL_POSITION"));
                // Listed only to a user with the TRIGGER privilege.
                var triggers = await connection.QueryAsync<string>(Command($@"
SELECT TRIGGER_NAME FROM information_schema.TRIGGERS
WHERE EVENT_OBJECT_SCHEMA = DATABASE() AND CAST(EVENT_OBJECT_TABLE AS BINARY) = {name} ORDER BY TRIGGER_NAME"));
                // Asked for the target only.
                var hidesTriggers = !server.IsMariaDb && !isSource && !await SeesTriggersAsync(connection, name);
                return new MySqlCopyTable
                {
                    Name = table,
                    Info = info,
                    Server = server,
                    Definition = definition,
                    Columns = MySqlTableCopySql.Columns(table, columns, definition, server.IsMariaDb),
                    Triggers = triggers.ToList(),
                    HidesTriggers = hidesTriggers
                };
            }

            // MySQL only. Without roles, whose privileges aren't in these lists: then the note is there although it needn't be.
            private async Task<bool> SeesTriggersAsync(MySqlConnection connection, string name)
            {
                // With partial_revokes (MySQL 8.0.16) a privilege on *.* can be revoked for one database, which the lists don't show:
                // then it proves nothing. SHOW, because naming a variable that a server doesn't have is an error.
                // Then _ and % in the database name of a grant are ordinary characters too, written with a backslash or without.
                var isPartlyRevocable = (await connection.QueryAsync(Command("SHOW GLOBAL VARIABLES WHERE Variable_name = 'partial_revokes' AND Value = 'ON'"))).Any();
                var isThisDatabase = isPartlyRevocable
                    ? "CAST(REPLACE(REPLACE(TABLE_SCHEMA, X'5C5F', '_'), X'5C25', '%') AS BINARY) = CAST(DATABASE() AS BINARY)"
                    : "DATABASE() LIKE TABLE_SCHEMA";
                return await connection.ExecuteScalarAsync<long>(Command($@"
SELECT (SELECT COUNT(*) FROM information_schema.USER_PRIVILEGES WHERE PRIVILEGE_TYPE = 'TRIGGER'{(isPartlyRevocable ? " AND FALSE" : "")})
     + (SELECT COUNT(*) FROM information_schema.SCHEMA_PRIVILEGES WHERE PRIVILEGE_TYPE = 'TRIGGER' AND {isThisDatabase})
     + (SELECT COUNT(*) FROM information_schema.TABLE_PRIVILEGES WHERE PRIVILEGE_TYPE = 'TRIGGER' AND TABLE_SCHEMA = DATABASE() AND CAST(TABLE_NAME AS BINARY) = {name})")) > 0;
            }

            // Needs an empty sql_mode (MySqlScriptGenerator says why). The source has it; the target's own mode is put back.
            // MariaDB shows a view here too, which isn't a base table and never gets here.
            private async Task<string> ShowCreateAsync(MySqlConnection connection, string table, bool hasEmptyMode)
            {
                var mode = hasEmptyMode ? null : await connection.ExecuteScalarAsync<string>(Command("SELECT @@SESSION.sql_mode"));
                if (mode is not null)
                {
                    await ExecuteAsync(connection, "SET SESSION sql_mode = ''", 0);
                }
                string text;
                await using (var command = new MySqlCommand($"SHOW CREATE TABLE {Quote(table)}", connection) { CommandTimeout = 0 })
                await using (var reader = await command.ExecuteReaderAsync(_ct))
                {
                    await reader.ReadAsync(_ct);
                    text = reader.GetString(1);
                }
                if (mode is not null)
                {
                    // After an error nothing but the ROLLBACK follows.
                    await ExecuteAsync(connection, $"SET SESSION sql_mode = '{mode.Replace("'", "''")}'", 0);
                }
                return text;
            }

            // A named lock belongs to one server: the source sees the target's only when they are the same, whatever the two connections
            // call it. A Galera cluster has no such locks; there two servers count as two.
            private async Task<bool> IsSameDatabaseAsync()
            {
                var name = $"'mdbnavigator {Guid.NewGuid():N}'";
                try
                {
                    await ExecuteAsync(_target, $"DO GET_LOCK({name}, 0)", 0);
                    var isSameServer = await _source.ExecuteScalarAsync<long?>(Command($"SELECT IS_USED_LOCK({name})")) is not null;
                    await ExecuteAsync(_target, $"DO RELEASE_LOCK({name})", 0);
                    return isSameServer && await DatabaseAsync(_source) == await DatabaseAsync(_target);
                }
                catch (MySqlException ex) when (MySqlTableEditor.IsRefusal(ex) && !_ct.IsCancellationRequested)
                {
                    return false;
                }
            }

            // DATABASE() has the name as the connection wrote it; where names have no case, that can differ.
            private Task<string?> DatabaseAsync(MySqlConnection connection)
                => connection.ExecuteScalarAsync<string>(Command("SELECT IF(@@lower_case_table_names = 0, DATABASE(), LOWER(DATABASE()))"));

            // ---- Commands ----

            private Task ExecuteAsync(MySqlConnection connection, string sql, int timeout) => ExecuteAsync(connection, sql, timeout, _ct);

            private static async Task ExecuteAsync(MySqlConnection connection, string sql, int timeout, CancellationToken ct)
            {
                await using var command = new MySqlCommand(sql, connection) { CommandTimeout = timeout };
                await command.ExecuteNonQueryAsync(ct);
            }

            private CommandDefinition Command(string sql) => new(sql, commandTimeout: 0, cancellationToken: _ct);
        }
    }
}
