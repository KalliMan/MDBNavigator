using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using Npgsql;
using System.Data;
using System.Runtime.CompilerServices;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL
{
    // Writes a table of another database type into this client's database. What it becomes here is worked out first
    // (PostgresTransferSql). The rows go in with one COPY ... FROM STDIN in text format, fed as they arrive, like an import's; the
    // new table, the rows, its key and the sequences are one transaction, so whatever goes wrong leaves nothing behind.
    // One COPY and not one for every so many rows: a table that refers to itself needs all its rows before its foreign key is
    // checked, and a statement trigger must run once.
    internal sealed class PostgresTransferWriter : ITableTransferWriter
    {
        private readonly PostgresClient _client;
        private readonly NpgsqlConnection _connection;

        public PostgresTransferWriter(PostgresClient client, NpgsqlConnection connection)
        {
            _client = client;
            _connection = connection;
        }

        public async Task<TransferReview> Review(SharedTable table, TableCopySpec spec, CancellationToken ct = default)
            => (await PlanAsync(_connection, table, spec, ct)).Plan.Review;

        public async Task<TableCopyResult> Write(ITableTransferSource source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
        {
            var copy = new Copy(_connection, source, spec, onStarted, onProgress, ct);
            var work = copy.RunAsync();
            if (await copy.IsGivenUpAsync(work))
            {
                _client.DisposeAfter(work);
                throw new OperationCanceledException("The copy was stopped.", ct);
            }
            return await work;
        }

        // Reads the catalog and writes nothing. With the connection's own time limit, so that a server that has gone silent
        // doesn't hold a review for ever.
        private static async Task<(PostgresTransferPlan Plan, PostgresEncoding Encoding)> PlanAsync(NpgsqlConnection connection, SharedTable table, TableCopySpec spec, CancellationToken ct)
        {
            var encoding = await PostgresEncoding.ReadAsync(connection, ct);
            var unwritable = await encoding.UnwritableAsync(connection, [spec.TargetSchema, spec.TargetTable], ct);
            if (spec.Mode == TableCopyMode.Append)
            {
                return unwritable.Count > 0 ? throw NotFound(connection, spec) : (await AppendPlanAsync(connection, table, spec, encoding, null, ct), encoding);
            }
            // Names that the database can't write can't be asked for either: there is no such schema, and no such table.
            var place = unwritable.Count > 0 ? new PostgresNewTable(!unwritable.Contains(spec.TargetSchema), false)
                : await PostgresNewTable.ReadAsync(connection, spec.TargetSchema, spec.TargetTable, ct);
            // More columns than a table can have are refused without asking.
            unwritable = [.. unwritable, .. await encoding.UnwritableAsync(connection, table.Columns.Take(PostgresTransferSql.MaxColumns).Select(column => column.Name), ct)];
            return (PostgresTransferSql.Create(table, spec.TargetSchema, spec.TargetTable, connection.Database, place, encoding, unwritable), encoding);
        }

        private static async Task<PostgresTransferPlan> AppendPlanAsync(NpgsqlConnection connection, SharedTable table, TableCopySpec spec, PostgresEncoding encoding, NpgsqlTransaction? transaction, CancellationToken ct)
            => PostgresTransferSql.Append(table,
                await PostgresTransferTarget.ReadAsync(connection, spec.TargetSchema, spec.TargetTable, transaction, ct)
                    ?? throw NotFound(connection, spec),
                encoding);

        private static DatabaseObjectNotFoundException NotFound(NpgsqlConnection connection, TableCopySpec spec)
            => new($"Table {spec.TargetSchema}.{spec.TargetTable} was not found in {connection.Database}.");

        // One copy and its state.
        private sealed class Copy
        {
            // Characters held back before they are written to the server.
            private const int ChunkChars = 64 * 1024;

            // How often onProgress is called; the caller thins it out (TableCopyLimits.ProgressIntervalMs).
            private const int ProgressIntervalMs = 250;

            // For commands that wait for another session's lock, or work on the whole table: the user has Stop.
            private const int NoTimeout = 0;

            // After a Stop: how long the server gets to end the COPY, and how long the user waits for all of it.
            private static readonly TimeSpan CancelPatience = TimeSpan.FromSeconds(3);
            private static readonly TimeSpan StopPatience = TimeSpan.FromSeconds(10);

            private const int Copying = 0, Saving = 1, GivenUp = 2;

            private readonly NpgsqlConnection _connection;
            private readonly ITableTransferSource _source;
            private readonly TableCopySpec _spec;
            private readonly Func<TableCopyStarted, Task> _onStarted;
            private readonly Func<long, Task> _onProgress;
            private readonly CancellationToken _userCt;
            // The user's Stop, passed on by another thread (RunAsync).
            private readonly CancellationTokenSource _stop = new();
            private readonly TaskCompletionSource _sourceEnds = new(TaskCreationOptions.RunContinuationsAsynchronously);
            // From the first row that is asked for.
            private bool _usesSource;
            private int _state = Copying;
            // The server's process behind the connection, and the transaction in it, for CancelServerAsync.
            private int _processId;
            private string _transaction = "";
            // What the source's rows threw; it goes to the caller as it is.
            private Exception? _sourceError;
            private long _rows;

            public Copy(NpgsqlConnection connection, ITableTransferSource source, TableCopySpec spec,
                Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct)
            {
                _connection = connection;
                _source = source;
                _spec = spec;
                _onStarted = onStarted;
                _onProgress = onProgress;
                _userCt = ct;
            }

            // Waits for the copy. True: it was stopped, the server doesn't answer, and the copy will never commit; the connection is
            // busy until the network notices. Never while the source is still read, because the caller disposes it then.
            public async Task<bool> IsGivenUpAsync(Task work)
            {
                var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await using var registration = _userCt.Register(stopped.SetResult);
                if (await Task.WhenAny(work, stopped.Task) == work || await Task.WhenAny(work, Task.Delay(StopPatience, CancellationToken.None)) == work
                    || (Volatile.Read(ref _usesSource) && await Task.WhenAny(work, _sourceEnds.Task) == work))
                {
                    return false;
                }
                return Interlocked.CompareExchange(ref _state, GivenUp, Copying) == Copying;
            }

            public async Task<TableCopyResult> RunAsync()
            {
                // By another thread: for each command that is running, Npgsql asks the server to cancel it before Cancel() returns, and
                // that takes 30 seconds when the server is silent.
                await using var stopped = _userCt.Register(() => _ = Task.Run(_stop.Cancel));
                try
                {
                    return await WriteAsync(_stop.Token);
                }
                // Whatever a stopped command throws. Not when rows may have stayed: the user must know that.
                catch (Exception ex) when (_userCt.IsCancellationRequested && ex is not (ChangesKeptException or OperationCanceledException))
                {
                    throw new OperationCanceledException("The copy was stopped.", ex, _userCt);
                }
                // A Stop breaks the connection too, when it comes while Npgsql waits for the start of a COPY.
                catch (Exception ex) when (!_userCt.IsCancellationRequested && ex != _sourceError && IsBroken(ex))
                {
                    throw new InvalidScriptException($"The connection to the target server broke during the copy. {(ex as PostgresException)?.MessageText ?? (ex.InnerException ?? ex).Message}", ex);
                }
                finally
                {
                    _sourceEnds.TrySetResult();
                }
            }

            private async Task<TableCopyResult> WriteAsync(CancellationToken ct)
            {
                _userCt.ThrowIfCancellationRequested();
                var (plan, encoding) = await PlanAsync(_connection, _source.Table, _spec, ct);
                Check(plan);

                var transaction = await _connection.BeginTransactionAsync(ct);
                try
                {
                    // BEGIN goes out with this command. It has the connection's time limit: without one, and with a server that has
                    // gone silent, the first command of a transaction doesn't end even when it is cancelled.
                    // xmloption: a text that is no whole XML document goes into an xml column too. No setting of the session changes
                    // how the other texts are read (tried); the copier's are for a target whose type reads by one of them (interval).
                    await ExecuteAsync(PostgresTableCopySql.SessionSettingsSql + " set local xmloption = 'content';", transaction, ct, null);
                    // Not the connection's own ProcessID: behind a connection pooler that is another process. Every transaction holds
                    // a lock on its own number (3/1234) until it ends, and no two have the same.
                    (_processId, _transaction) = await _connection.QuerySingleAsync<(int, string)>(PostgresCommands.Command(
                        "select pid, virtualxid from pg_catalog.pg_locks where pid = pg_catalog.pg_backend_pid() and locktype = 'virtualxid' and virtualxid = virtualtransaction", ct: ct, transaction: transaction));

                    if (_spec.Mode == TableCopyMode.Append)
                    {
                        // The target stays as it is reviewed until the copy ends: nobody can drop it or change a column meanwhile.
                        // COPY takes the same lock, but Npgsql gives its start 30 seconds, and another session can keep the lock longer.
                        // Who may write only some columns can't lock the table, and gets those 30 seconds.
                        if (plan.CanLockTarget)
                        {
                            await ExecuteAsync($"lock table only {PostgresTableCopySql.QualifiedName(_spec.TargetSchema, _spec.TargetTable)} in row exclusive mode", transaction, ct, NoTimeout);
                        }
                        plan = await AppendPlanAsync(_connection, _source.Table, _spec, encoding, transaction, ct);
                        Check(plan);
                    }
                    else
                    {
                        await ExecuteAsync(plan.NewTable!, transaction, ct, NoTimeout);
                    }

                    await _onStarted(new TableCopyStarted { EstimatedRows = _source.Table.EstimatedRows, SkippedColumns = plan.Review.SkippedColumns });
                    await CopyRowsAsync(plan.Columns, ct);

                    // The key after the rows: one index build instead of an index update for every row.
                    if (plan.AddPrimaryKey is { } addKey)
                    {
                        await ExecuteAsync(addKey, transaction, ct, NoTimeout);
                    }
                    // COPY doesn't move a sequence. A new table's are known only now that it is there; read by this transaction, which
                    // alone can see them.
                    var numbered = plan.Columns.Select(column => column.Target).ToList();
                    if (numbered.Any(column => column.IsNewIdentity))
                    {
                        numbered = [.. (await PostgresTransferTarget.ReadAsync(_connection, _spec.TargetSchema, _spec.TargetTable, transaction, ct))!.Columns];
                    }
                    foreach (var column in numbered.Where(column => _rows > 0 && column.MovesSequence))
                    {
                        await ExecuteAsync(PostgresTransferSql.MoveSequence(_spec.TargetSchema, _spec.TargetTable, column), transaction, ct, NoTimeout);
                    }

                    // The last moment to stop.
                    _userCt.ThrowIfCancellationRequested();
                    if (Interlocked.CompareExchange(ref _state, Saving, Copying) != Copying)
                    {
                        throw new OperationCanceledException("The copy was stopped.", _userCt);
                    }
                    await PostgresTableCopier.CommitAsync(_connection, transaction, _spec, _rows);
                    return new TableCopyResult { RowsCopied = _rows, SkippedColumns = plan.Review.SkippedColumns, Notes = plan.Review.Notes(_source.RowRemarks) };
                }
                finally
                {
                    // Rolls back what wasn't committed.
                    await PostgresTransferReader.EndAsync(transaction);
                }
            }

            private static void Check(PostgresTransferPlan plan)
            {
                if (plan.Review.Blocker is { } blocker)
                {
                    throw new InvalidScriptException(blocker);
                }
            }

            // The source's rows into the table. The server's own checks of the rows (its foreign keys, a trigger for the statement) are
            // over when this returns.
            private async Task CopyRowsAsync(IReadOnlyList<PostgresTransferColumn> columns, CancellationToken ct)
            {
                NpgsqlCopyTextWriter? writer = await _connection.BeginTextImportAsync(
                    PostgresTableCopySql.CopyIn(_spec.TargetSchema, _spec.TargetTable, columns.Select(column => column.Target.Name).ToList()), ct);
                // A big copy takes as long as it takes; the user has Stop.
                writer.Timeout = Timeout.Infinite;

                using var giveUp = new CancellationTokenSource();
                var cancelling = Task.CompletedTask;
                // While the server is busy (a slow trigger, another session's lock) it reads nothing, and a write waits for it. Npgsql
                // can't be stopped there: its writer ignores the token, and the stream below breaks the connection and leaves the
                // server working. So the server is told, over a second connection; only when that doesn't help is this one broken.
                var stopping = ct.Register(() =>
                {
                    giveUp.CancelAfter(CancelPatience);
                    cancelling = CancelServerAsync();
                });
                try
                {
                    await SendRowsAsync(writer, columns, giveUp.Token, ct);

                    // Disposing the writer completes the COPY: that is the success path only.
                    var done = writer;
                    writer = null;
                    await done.DisposeAsync();
                }
                // A value that only the server can judge: an enum's, a domain's check, a type of an extension. COPY's CONTEXT names the
                // row, which is gone by now, and the column. 22 and 23 are the classes of data and of constraints, and 42 is how some
                // types say that a text isn't theirs (hstore, regclass). Not every class: a time limit of the login's names a column too.
                catch (PostgresException ex) when (ex.SqlState[..2] is "22" or "23" or "42")
                {
                    var names = columns.Select(column => column.Target.Name).ToList();
                    // For JSON a line about the place inside the value comes first.
                    var where = ex.Where is { } context && context.StartsWith("JSON data, line ", StringComparison.Ordinal) ? context[(context.IndexOf('\n') + 1)..] : ex.Where;
                    if (PostgresTableImporter.PlaceFrom(where, _spec.TargetTable, names) is { Column: { } name } place)
                    {
                        throw new TransferValueException(_source.Table, columns.Select(column => column.Source).ToList(), null, place.Row, names.IndexOf(name),
                            PostgresErrorDescriber.Describe(ex, withContext: false), ex);
                    }
                    throw;
                }
                finally
                {
                    await stopping.DisposeAsync();
                    await cancelling;
                    if (writer is not null)
                    {
                        // Never dispose a writer after an error: that completes the COPY. The server may be busy here too.
                        await CancelServerAsync();
                        try
                        {
                            writer.Timeout = (int)CancelPatience.TotalMilliseconds;
                            await writer.CancelAsync();
                        }
                        catch (Exception)
                        {
                            // Both throw when the connection has broken, and that mustn't hide the first error. The transaction rolls
                            // back either way.
                        }
                    }
                }
                ct.ThrowIfCancellationRequested();
            }

            private async Task SendRowsAsync(NpgsqlCopyTextWriter copy, IReadOnlyList<PostgresTransferColumn> columns, CancellationToken giveUp, CancellationToken ct)
            {
                // Straight to the writer's stream, which honours a token. Strict: half of a character is an error and never a "?".
                // Not disposed: that would write what is left in it, also after an error.
                var writer = new StreamWriter(copy.BaseStream, new UTF8Encoding(false, throwOnInvalidBytes: true), ChunkChars, leaveOpen: true);
                var sources = columns.Select(column => column.Source).ToList();
                var values = new string?[columns.Count];
                var text = new StringBuilder();
                var nextProgress = Environment.TickCount64 + ProgressIntervalMs;

                await foreach (var row in ReadRowsAsync(sources, ct))
                {
                    _rows++;
                    for (var i = 0; i < values.Length; i++)
                    {
                        (values[i], var problem) = columns[i].ToCopy(row[i]);
                        if (problem is not null)
                        {
                            throw new TransferValueException(_source.Table, sources, row, _rows, i, problem);
                        }
                    }
                    PostgresTableImportSql.AppendCopyLine(text, values);
                    if (text.Length >= ChunkChars)
                    {
                        await WriteAsync(writer, text, giveUp);
                    }
                    // Here and not from a timer, so that an error of the caller's ends the copy like one of the rows, and never comes
                    // when they are saved.
                    if (Environment.TickCount64 >= nextProgress)
                    {
                        await _onProgress(_rows);
                        nextProgress = Environment.TickCount64 + ProgressIntervalMs;
                    }
                }
                await WriteAsync(writer, text, giveUp);
                await writer.FlushAsync(giveUp);
                await _onProgress(_rows);
            }

            private static async Task WriteAsync(StreamWriter writer, StringBuilder text, CancellationToken ct)
            {
                foreach (var chunk in text.GetChunks())
                {
                    await writer.WriteAsync(chunk, ct);
                }
                text.Clear();
            }

            // The source's rows. Notes what it throws, and when it is no longer used.
            private async IAsyncEnumerable<string?[]> ReadRowsAsync(IReadOnlyList<SharedColumn> columns, [EnumeratorCancellation] CancellationToken ct)
            {
                IAsyncEnumerator<string?[]>? reader = null;
                try
                {
                    // In this order: IsGivenUpAsync looks at _usesSource only after a Stop, so one of the two notices the other.
                    Interlocked.Exchange(ref _usesSource, true);
                    _userCt.ThrowIfCancellationRequested();
                    reader = _source.ReadRows(columns, ct).GetAsyncEnumerator(ct);
                    while (await NextAsync(reader, ct))
                    {
                        yield return reader.Current;
                    }
                }
                finally
                {
                    if (reader is not null)
                    {
                        await reader.DisposeAsync();
                    }
                    _sourceEnds.TrySetResult();
                }
            }

            private async ValueTask<bool> NextAsync(IAsyncEnumerator<string?[]> reader, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    return await reader.MoveNextAsync();
                }
                catch (Exception ex)
                {
                    _sourceError = ex;
                    throw;
                }
            }

            // Ends what the server is doing for this copy. Any error means that it couldn't be told; the COPY then ends with the
            // connection. Only while this copy's transaction runs: when the second connection takes longer than it is waited for, the
            // cancel comes late, and by then the process can be working for somebody else (the connection is back in the pool).
            private async Task CancelServerAsync()
            {
                try
                {
                    await CancelAsync().WaitAsync(CancelPatience);
                }
                catch (Exception)
                {
                }

                async Task CancelAsync()
                {
                    await using var other = (NpgsqlConnection)((ICloneable)_connection).Clone();
                    await other.OpenAsync();
                    await using var cancel = new NpgsqlCommand("select pg_catalog.pg_cancel_backend(pid) from pg_catalog.pg_locks where pid = @id and locktype = 'virtualxid' and virtualxid = @transaction", other);
                    cancel.Parameters.AddWithValue("id", _processId);
                    cancel.Parameters.AddWithValue("transaction", _transaction);
                    await cancel.ExecuteNonQueryAsync();
                }
            }

            // timeout in seconds; null: the connection's own.
            private async Task ExecuteAsync(string sql, NpgsqlTransaction transaction, CancellationToken ct, int? timeout)
            {
                await using var command = new NpgsqlCommand(sql, _connection, transaction);
                if (timeout is { } seconds)
                {
                    command.CommandTimeout = seconds;
                }
                await command.ExecuteNonQueryAsync(ct);
            }

            // Whether the error is that this connection broke, or that the server ended it. The app's own errors (a refused value) say
            // what they mean, also when the connection had to be broken after them.
            private bool IsBroken(Exception ex)
                => ex is PostgresException { InvariantSeverity: "FATAL" or "PANIC" }
                    || (ex is not (PostgresException or InvalidScriptException) && _connection.FullState is ConnectionState.Broken or ConnectionState.Closed);
        }
    }
}
