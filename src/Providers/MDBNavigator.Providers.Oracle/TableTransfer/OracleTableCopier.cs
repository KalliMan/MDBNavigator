using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using System.Runtime.ExceptionServices;

namespace MDBNavigator.Providers.Oracle
{
    // Copies a table from another Oracle schema or server into this client's schema, as the other servers' copiers do. The rows go through this process: one
    // SELECT, and INSERTs of up to 2,000 rows each (OracleRowWriter), never more rows in memory than one of them has. What is made and what may be copied is
    // worked out first (OracleTableCopySql).
    // - The target's side is OracleTableFill's, which an import shares: a new table under a temporary name, or one transaction.
    // - The source only gets SELECTs, in a read-only transaction: its definition and its rows are those of one moment.
    // - Every statement ends within about 6 seconds after a Stop, or its connection is given up (OracleGuardedTransaction).
    internal sealed class OracleTableCopier : ITableCopier
    {
        // A table that was made or changed in the last second or so can't be read in a read-only transaction. (OracleTableEditor has the same.)
        private const int JustChanged = 1466;
        private const int JustChangedAttempts = 7;
        private static readonly TimeSpan JustChangedPause = TimeSpan.FromMilliseconds(500);

        private const int TooLongForItsType = 910;

        private readonly OracleClient _client;

        internal OracleTableCopier(OracleClient client) => _client = client;

        public async Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
        {
            if (source is not OracleClient oracleSource)
            {
                throw new InvalidScriptException("Copying between different database types is not supported yet.");
            }
            oracleSource.CheckSchema(spec.SourceSchema);
            _client.CheckSchema(spec.TargetSchema);
            OracleIdentifier.WriteInput(spec.SourceTable, nameof(spec.SourceTable));
            OracleIdentifier.WriteInput(spec.TargetTable, nameof(spec.TargetTable));
            return await new Copy(_client, oracleSource, spec, onStarted, onProgress, ct).RunAsync();
        }

        // One copy and its state.
        private sealed class Copy
        {
            private readonly OracleClient _targetClient;
            private readonly OracleClient _sourceClient;
            private readonly TableCopySpec _spec;
            private readonly Func<TableCopyStarted, Task> _onStarted;
            private readonly Func<long, Task> _onProgress;
            private readonly CancellationToken _ct;
            private readonly OracleGuardedTransaction _source;
            private readonly OracleTableFill _target;
            private OracleGuardedTransaction.Reading? _reading;

            internal Copy(OracleClient target, OracleClient source, TableCopySpec spec, Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct)
            {
                _targetClient = target;
                _sourceClient = source;
                _spec = spec;
                _onStarted = onStarted;
                _onProgress = onProgress;
                _ct = ct;
                _source = new OracleGuardedTransaction(source.Connection, source.Connections, source.Session);
                _target = new OracleTableFill(target, spec.TargetTable, "copy", ct);
            }

            internal async Task<TableCopyResult> RunAsync()
            {
                try
                {
                    var result = await (_spec.Mode == TableCopyMode.Create ? CreateAsync() : AppendAsync());
                    await EndSourceAsync();
                    await _target.EndAsync();
                    return result;
                }
                catch (Exception ex)
                {
                    var failure = Explained(ex);
                    await EndSourceAsync();
                    var kept = await _target.UndoAsync();
                    if (ex is not ChangesKeptException && kept is not null)
                    {
                        // Without the server's text, a stop has nothing to say but what stayed.
                        throw new ChangesKeptException(ex is OperationCanceledException || _ct.IsCancellationRequested ? kept : $"{Sentence(failure.Message)} {kept}", ex);
                    }
                    ExceptionDispatchInfo.Throw(failure);
                    throw;
                }
            }

            private async Task<TableCopyResult> CreateAsync()
            {
                var (source, plan) = await OpenSourceAsync(table => OracleTableCopySql.Create(table, _spec.TargetSchema, _targetClient.Session, _targetClient.Server));
                var table = await _target.CheckNewAsync(source.Columns.Select(column => column.Name), source.Key.Count > 0, plan.Identity is not null);
                await _onStarted(new TableCopyStarted { EstimatedRows = Estimate(source), SkippedColumns = plan.Skipped });
                try
                {
                    await _target.MakeAsync(table, plan.CreateTable!);
                }
                catch (OracleStatementException ex) when (ex.Number == TooLongForItsType && OracleTableCopySql.LongTexts(source) is { Count: > 0 } columns)
                {
                    throw new InvalidScriptException($"The target server keeps at most 4,000 bytes in a VARCHAR2 and 2,000 in a RAW (its MAX_STRING_SIZE setting), and the source's {string.Join(", ", columns)} can have more.", ex);
                }
                catch (OracleStatementException ex) when (OracleTableCopySql.IsAboutAnExpression(ex.Number) && OracleTableCopySql.WithExpressions(source) is { Count: > 0 } columns)
                {
                    throw new InvalidScriptException($"The target server doesn't take the definition of the new table. It may be an expression of {string.Join(", ", columns)}. {_target.Named(ex.Message)}", ex);
                }
                return await CopyRowsAsync(plan);
            }

            private async Task<TableCopyResult> AppendAsync()
            {
                // The target first: with its lock its definition stays as it is.
                var target = await _target.OpenExistingAsync();
                var (source, plan) = await OpenSourceAsync(table => OracleTableCopySql.Append(table, target));
                await _onStarted(new TableCopyStarted { EstimatedRows = Estimate(source), SkippedColumns = plan.Skipped });
                return await CopyRowsAsync(plan);
            }

            private async Task<TableCopyResult> CopyRowsAsync(OracleCopyPlan plan)
            {
                var writer = _target.OpenWriter(plan.Writes.Select(write => write.Target).ToList());
                var reader = new OracleCopyReader(plan, _sourceClient.Session);
                for (var isLast = false; !isLast;)
                {
                    (var rows, isLast) = await FromSourceAsync(() => _reading!.ReadAsync((running, data) => reader.Next(running, data, plan.Identity)));
                    await writer.WriteAsync(rows, _ct);
                    await _onProgress(writer.Written);
                }
                var note = await _target.SaveAsync(plan.Identity, reader.Furthest);
                return new TableCopyResult { RowsCopied = writer.Written, SkippedColumns = plan.Skipped, Notes = note is null ? plan.Notes : [.. plan.Notes, note] };
            }

            // ---- The source ----

            // Reads the definition, plans, and starts the SELECT, before anything is made in the target.
            private Task<(OracleCopyTable Table, OracleCopyPlan Plan)> OpenSourceAsync(Func<OracleCopyTable, OracleCopyPlan> plan) => FromSourceAsync(async () =>
            {
                for (var attempt = 1; ; attempt++)
                {
                    await _source.ChangeAsync("SET TRANSACTION READ ONLY", [], OracleCommands.TimeoutSeconds, _ct);
                    var table = await OracleCopyCatalog.ReadSourceAsync(_source, _sourceClient.Session, _spec.SourceSchema, _spec.SourceTable, withKey: _spec.Mode == TableCopyMode.Create, withExtras: _spec.Mode == TableCopyMode.Create, _ct);
                    var planned = plan(table);
                    var command = _source.Command(OracleTableCopySql.Select(planned, table), []);
                    command.InitialLOBFetchSize = OracleCopyReader.LobPrefetch;
                    command.InitialLONGFetchSize = -1;
                    command.FetchSize = OracleCopyReader.FetchBytes;
                    try
                    {
                        _reading = await _source.OpenAsync(command, _ct);
                        return (table, planned);
                    }
                    catch (OracleStatementException ex) when (ex.Number == JustChanged && attempt < JustChangedAttempts)
                    {
                        await _source.EndAsync();
                        await Task.Delay(JustChangedPause, _ct);
                    }
                }
            });

            private async Task EndSourceAsync()
            {
                if (_reading is not null)
                {
                    await _reading.DisposeAsync();
                }
                await _source.EndAsync();
                if (_source.StillBusy is { } busy)
                {
                    _sourceClient.DisposeAfter(busy);
                }
            }

            private static async Task<T> FromSourceAsync<T>(Func<Task<T>> call)
            {
                try
                {
                    return await call();
                }
                // The text of the error doesn't say which of the two connections it was.
                catch (OracleDatabaseException ex)
                {
                    throw new InvalidScriptException("The connection to the source server broke during the copy.", ex);
                }
                catch (TimeoutException ex)
                {
                    throw new InvalidScriptException("The source server didn't answer in time.", ex);
                }
            }

            private static long? Estimate(OracleCopyTable source) => source.Info.Rows is > 0 and var rows ? rows : null;

            // ---- Errors ----

            private Exception Explained(Exception ex) => ex switch
            {
                OracleRowRefusedException refused => new InvalidScriptException($"Row {refused.Row.ToString(System.Globalization.CultureInfo.InvariantCulture)} of the source: {_target.Named(refused.Message)}", refused.InnerException),
                OracleDatabaseException or OracleGuardedTransaction.NotConfirmedException => new InvalidScriptException("The connection to the target server broke during the copy.", ex),
                TimeoutException => new InvalidScriptException("The target server didn't answer in time.", ex),
                OracleStatementException refused => new InvalidScriptException(_target.Named(refused.Message), refused),
                _ => ex
            };

            private static string Sentence(string text) => text.EndsWith('.') ? text : text + ".";
        }
    }
}
