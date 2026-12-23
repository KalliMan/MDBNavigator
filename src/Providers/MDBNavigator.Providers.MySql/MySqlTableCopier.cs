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
    // - The target's side is MySqlTableFill's, which a CSV import shares: a new table under a temporary name, or one transaction.
    // - The source only gets SELECTs, in a read-only transaction with a snapshot.
    internal sealed class MySqlTableCopier : ITableCopier
    {
        // How long a stopped copy may take to end before the user gets the answer. The driver ends a statement with KILL QUERY, and after
        // 2 seconds without an answer it closes the connection; dropping the new table comes on top. Longer means a network that
        // doesn't answer. What is left then can only undo.
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        private const int SyntaxError = 1064;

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
            if (await Task.WhenAny(work, PatienceEndsAsync(ct)) != work && copy.Target.TryLeave())
            {
                // Both connections stay with it until it ends.
                _client.DisposeAfter(work);
                mySqlSource.DisposeAfter(work);
                throw copy.Target.LeftBehind is { } message ? new ChangesKeptException(message, new OperationCanceledException(ct)) : new OperationCanceledException(ct);
            }
            return await work;
        }

        // The schema is the connection's database, as for scripts and Edit Data.
        internal static void CheckSchema(MySqlClient client, string schema)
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
            private long _rows;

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
                Target = new MySqlTableFill(target, spec.TargetTable, "copy", ct);
            }

            public MySqlTableFill Target { get; }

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
                    if (await Target.UndoAsync(ex) is { } kept)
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

                var (session, newTable) = await Target.OpenNewAsync(_ => MySqlTableCopySql.CreateSqlMode);
                if (!session.ExplicitTimestamps)
                {
                    // Off, a "timestamp NOT NULL" gets a default and ON UPDATE that the source doesn't have. The server may refuse this to
                    // the user (MySQL); then the copy fails with its words.
                    await ExecuteAsync(_target, "SET SESSION explicit_defaults_for_timestamp = 1", 0);
                }

                var collations = (await _target.QueryAsync<string>(Command($"SELECT {(_targetClient.Server.IsMariaDb ? "FULL_COLLATION_NAME" : "COLLATION_NAME")} FROM information_schema.COLLATION_CHARACTER_SET_APPLICABILITY")))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var plan = MySqlTableCopySql.Create(source, _targetClient.Server, collations, await IsSameDatabaseAsync());

                await _onStarted(new TableCopyStarted { EstimatedRows = Estimate(source), SkippedColumns = plan.Skipped });
                try
                {
                    await Target.MakeAsync(newTable, plan.CreateTable!(newTable.TemporaryName));
                }
                catch (MySqlException ex) when (IsAboutAnExpression(ex) && WithExpressions(source) is { Length: > 0 } columns && !_ct.IsCancellationRequested)
                {
                    // An expression that the other server doesn't know. Its words name no column.
                    throw new InvalidScriptException($"The target server doesn't take the definition of the new table. It may be an expression of {columns}, which it reads differently. {Described(ex)}", ex);
                }
                // No transaction: nobody looks at the table before it has its name, dropping it undoes everything at once, and a
                // server with a limit for a transaction's size takes a big table too.
                var notes = await CopyRowsAsync(source, plan, session.MaxAllowedPacket);

                await Target.SaveAsync(_rows);
                return new TableCopyResult { RowsCopied = _rows, SkippedColumns = plan.Skipped, Notes = notes };
            }

            // ---- An existing table ----

            private async Task<TableCopyResult> AppendAsync()
            {
                var source = await OpenSourceAsync(readsVirtualColumns: true);

                var (session, target) = await Target.OpenExistingAsync(MySqlTableCopySql.AppendSqlMode);
                // The request compares only names on one connection. This is the table itself, however it is reached.
                if (await IsSameDatabaseAsync() && string.Equals(_spec.SourceTable, _spec.TargetTable, session.LowerCaseNames == 0 ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidScriptException("A table can't be copied into itself.");
                }
                var plan = MySqlTableCopySql.Append(source, target);

                await _onStarted(new TableCopyStarted { EstimatedRows = Estimate(source), SkippedColumns = plan.Skipped });
                if (plan.InUtc)
                {
                    await Target.ToUtcAsync();
                }
                var notes = await CopyRowsAsync(source, plan, session.MaxAllowedPacket);

                await Target.SaveAsync(_rows);
                return new TableCopyResult { RowsCopied = _rows, SkippedColumns = plan.Skipped, Notes = notes };
            }

            // ---- The rows ----

            // Returns the plan's notes and those that the values call for.
            private async Task<IReadOnlyList<string>> CopyRowsAsync(MySqlCopyTable source, MySqlCopyPlan plan, long targetPacket)
            {
                var writer = await Target.OpenWriterAsync(plan.Writes.Select(write => write.Target).Concat(plan.Fills.Select(fill => fill.Target)), targetPacket, plan.Computed, plan.AreShortNamesSure);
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
                if (await Task.WhenAny(closing, Task.Delay(MySqlTableFill.RollbackPatience)) != closing)
                {
                    _sourceClient.DisposeAfter(closing);
                }
            }

            // ---- The end ----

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
                // As in an import: "at row 2" can be a row of a trigger's own statement, which ran for any of the rows sent together.
                if (ex is MySqlRowRefusedException { Row: not null, InnerException: { } inner } refused && Target.MayHaveTriggers)
                {
                    return new InvalidScriptException($"{Sentence(refused.Text)} The target has triggers, or may have some that this user can't see, so the row isn't known: this can be about a row that one of them wrote.", inner);
                }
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
                var session = await MySqlCopyCatalog.SessionAsync(_source, _ct);
                await ExecuteAsync(_source, $"SET SESSION sql_mode = '{MySqlTableCopySql.SourceSqlMode}', time_zone = '+00:00', lock_wait_timeout = 50, net_write_timeout = {MySqlTableFill.IdleSeconds}, wait_timeout = {MySqlTableFill.IdleSeconds}"
                    + (_sourceClient.Server.IsMariaDb ? ", " + MySqlTableFill.NoIdleLimits : ""), 0);
                await ExecuteAsync(_source, "SET TRANSACTION ISOLATION LEVEL REPEATABLE READ", 0);
                await ExecuteAsync(_source, "START TRANSACTION WITH CONSISTENT SNAPSHOT, READ ONLY", 0);
                var rowMode = MySqlTableCopySql.RowSqlMode(session.SqlMode).Replace("'", "''");
                if (readsVirtualColumns)
                {
                    await OpenVirtualColumnsAsync(rowMode);
                }
                var table = await MySqlCopyCatalog.ReadTableAsync(_source, _sourceClient.Server, _spec.SourceTable, isSource: true, _ct)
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
