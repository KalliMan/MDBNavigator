using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using Oracle.ManagedDataAccess.Types;
using System.Globalization;
using System.Runtime.ExceptionServices;

namespace MDBNavigator.Providers.Oracle
{
    // Writes a table of another database type into this client's schema. What it becomes here is worked out first (OracleTransferSql). The table, the transaction and
    // the end are OracleTableFill's and the INSERTs OracleRowWriter's, as in a copy within the type and an import.
    internal sealed class OracleTransferWriter : ITableTransferWriter
    {
        // The last number that an identity column's sequence can give.
        private const string LastNumber = "9999999999999999999999999999";

        private readonly OracleClient _client;

        internal OracleTransferWriter(OracleClient client) => _client = client;

        public async Task<TransferReview> Review(SharedTable table, TableCopySpec spec, CancellationToken ct = default)
        {
            _client.CheckSchema(spec.TargetSchema);
            var transaction = new OracleGuardedTransaction(_client.Connection, _client.Connections, _client.Session);
            try
            {
                if (spec.Mode == TableCopyMode.Append)
                {
                    return OracleTransferSql.Append(table, await OracleCopyCatalog.ReadTargetAsync(transaction, _client.Session, spec.TargetSchema, spec.TargetTable, ct)).Review;
                }
                return (await PlanAsync(table, spec.TargetTable, (columns, hasKey, hasIdentity) => new OracleNewTable(_client, transaction, spec.TargetTable, "copy").CheckAsync(columns, hasKey, hasIdentity, ct))).Review;
            }
            catch (OracleDatabaseException ex)
            {
                throw new InvalidScriptException("The connection to the target server broke.", ex);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException("The target server didn't answer in time.", ex);
            }
            finally
            {
                await transaction.EndAsync();
                if (transaction.StillBusy is { } busy)
                {
                    _client.DisposeAfter(busy);
                }
            }
        }

        // check: asks the server whether the names are possible and free, and whether the user may do all of it. What it says is a remark, so that the user sees
        // everything else too.
        private async Task<OracleTransferPlan> PlanAsync(SharedTable source, string table, Func<IEnumerable<string>, bool, bool, Task> check)
        {
            var plan = OracleTransferSql.Create(source, table, null, _client.Session, _client.Server);
            var names = source.Columns.Select(column => column.Name).ToList();
            // Names that no table can have aren't asked for: the plan says what is wrong with them.
            if (OracleTransferSql.InvalidName("table", table) is not null || names.Any(name => OracleTransferSql.InvalidName("column", name) is not null))
            {
                return plan;
            }
            try
            {
                if (OracleRowWriter.NameProblem("schema", _client.OpenSchema) is { } problem)
                {
                    throw new InvalidScriptException(problem);
                }
                await check(names, plan.HasKey, plan.Numbered is not null);
                return plan;
            }
            catch (InvalidScriptException ex)
            {
                return OracleTransferSql.Create(source, table, ex.Message, _client.Session, _client.Server);
            }
        }

        public async Task<TableCopyResult> Write(ITableTransferSource source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
        {
            _client.CheckSchema(spec.TargetSchema);
            ct.ThrowIfCancellationRequested();
            return await new Copy(this, source, spec, onStarted, onProgress, ct).RunAsync();
        }

        // One copy and its state.
        private sealed class Copy
        {
            private readonly OracleTransferWriter _writer;
            private readonly ITableTransferSource _source;
            private readonly TableCopySpec _spec;
            private readonly Func<TableCopyStarted, Task> _onStarted;
            private readonly Func<long, Task> _onProgress;
            private readonly CancellationToken _ct;
            private readonly OracleTableFill _fill;
            private IReadOnlyList<OracleTransferColumn> _columns = [];
            private IReadOnlyList<SharedColumn> _sources = [];
            // The rows that are being sent, for the one that the server refuses, and how many were sent before them.
            private readonly List<string?[]> _waiting = [];
            private long _sent;
            // What the source's rows or the caller's own code threw; it goes to the caller as it is.
            private Exception? _foreignError;

            internal Copy(OracleTransferWriter writer, ITableTransferSource source, TableCopySpec spec, Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct)
            {
                _writer = writer;
                _source = source;
                _spec = spec;
                _onStarted = onStarted;
                _onProgress = onProgress;
                _ct = ct;
                _fill = new OracleTableFill(writer._client, spec.TargetTable, "copy", ct);
            }

            internal async Task<TableCopyResult> RunAsync()
            {
                try
                {
                    var result = await WriteAsync();
                    await _fill.EndAsync();
                    return result;
                }
                catch (Exception ex)
                {
                    var failure = ex == _foreignError ? ex : Explained(ex);
                    var kept = await _fill.UndoAsync();
                    if (ex is ChangesKeptException)
                    {
                        throw;
                    }
                    // Whatever a stopped statement or the source throws then. Not when something stayed: the user must know that.
                    if (_ct.IsCancellationRequested)
                    {
                        throw kept is null ? new OperationCanceledException("The copy was stopped.", ex, _ct) : new ChangesKeptException(kept, ex);
                    }
                    if (kept is not null)
                    {
                        throw new ChangesKeptException($"{Sentence(failure.Message)} {kept}", ex);
                    }
                    ExceptionDispatchInfo.Throw(failure);
                    throw;
                }
            }

            private async Task<TableCopyResult> WriteAsync()
            {
                var (plan, target) = await (_spec.Mode == TableCopyMode.Create ? MakeAsync() : OpenAsync());
                _columns = plan.Columns;
                _sources = _columns.Select(column => column.Source).ToList();
                await TellAsync(() => _onStarted(new TableCopyStarted { EstimatedRows = _source.Table.EstimatedRows, SkippedColumns = plan.Review.SkippedColumns }));

                var writes = _columns.Select(column => column.Write).ToList();
                var order = OracleWrite.InOrder(writes);
                var identity = plan.Numbered is { } column ? new OracleIdentity(column.Written, "BY DEFAULT", 0, 1, OracleDecimal.Parse(LastNumber))
                    : target is null ? null : OracleTableCopySql.WrittenIdentity(target, writes.Select(write => write.Written).ToList());
                var numbered = identity is null ? -1 : writes.FindIndex(write => write.Written == identity.Written);
                var (isNumbered, highest) = await SendRowsAsync(_fill.OpenWriter(order.Select(i => writes[i]).ToList()), order, numbered);

                // Of a table that exists only whether there are numbers counts (OracleTableFill.SaveAsync). A new one counts from 1 when the highest is below.
                var furthest = plan.Numbered is null ? (isNumbered ? OracleDecimal.Zero : (OracleDecimal?)null) : highest is { } number && number >= 1 ? number : null;
                var isBeyond = plan.Numbered is not null && furthest is { } last && OracleTableCopySql.Next(identity!, last) is null;
                var note = await _fill.SaveAsync(identity, isBeyond ? null : furthest);
                return new TableCopyResult
                {
                    RowsCopied = _sent,
                    SkippedColumns = plan.Review.SkippedColumns,
                    Notes = [.. plan.Review.Notes(_source.RowRemarks), .. note is null ? [] : new[] { note },
                        .. isBeyond ? new[] { $"The highest number of {plan.Numbered!.Name} is beyond what Oracle numbers by itself, so new rows get the numbers from 1. Give the column other numbers before you add rows." } : []]
                };
            }

            private async Task<(OracleTransferPlan Plan, OracleCopyTable? Target)> MakeAsync()
            {
                OracleNewTable? table = null;
                var plan = Checked(await _writer.PlanAsync(_source.Table, _spec.TargetTable, async (columns, hasKey, hasIdentity) => table = await _fill.CheckNewAsync(columns, hasKey, hasIdentity)));
                await _fill.MakeAsync(table!, name => plan.CreateTable!($"{OracleIdentifier.Write(_writer._client.OpenSchema)}.{name}"));
                return (plan, null);
            }

            private async Task<(OracleTransferPlan Plan, OracleCopyTable? Target)> OpenAsync()
            {
                // With its lock its definition stays as it is.
                var target = await _fill.OpenExistingAsync();
                return (Checked(OracleTransferSql.Append(_source.Table, target)), target);
            }

            private static OracleTransferPlan Checked(OracleTransferPlan plan) => plan.Review.Blocker is { } blocker ? throw new InvalidScriptException(blocker) : plan;

            // ---- The rows ----

            // numbered: the place of the column whose next number has to be behind the rows, or -1.
            private async Task<(bool IsNumbered, OracleDecimal? Highest)> SendRowsAsync(OracleRowWriter writer, int[] order, int numbered)
            {
                var (isNumbered, highest) = (false, (OracleDecimal?)null);
                var values = new List<object?[]>();
                var chars = 0L;
                async Task SendAsync()
                {
                    await writer.WriteAsync(values, _ct);
                    _sent += values.Count;
                    _waiting.Clear();
                    values.Clear();
                    chars = 0;
                    await TellAsync(() => _onProgress(_sent));
                }

                await using var rows = _source.ReadRows(_sources, _ct).GetAsyncEnumerator(_ct);
                while (await NextAsync(rows))
                {
                    var row = rows.Current;
                    _waiting.Add(row);
                    var read = new object?[order.Length];
                    for (var i = 0; i < order.Length; i++)
                    {
                        (read[i], var problem) = _columns[order[i]].Read(row[order[i]]);
                        if (problem is not null)
                        {
                            // What the server says about the rows before comes first.
                            await writer.WriteAsync(values, _ct);
                            throw Refused(row, _sent + _waiting.Count, order[i], problem);
                        }
                        if (order[i] == numbered && read[i] is string number)
                        {
                            isNumbered = true;
                            // The driver can't parse every number of 40 digits. No column that a new table numbers has more than 38.
                            highest = _spec.Mode == TableCopyMode.Create ? OracleCopyReader.Further(highest, OracleDecimal.Parse(number), countsDown: false) : null;
                        }
                        chars += row[order[i]]?.Length ?? 0;
                    }
                    values.Add(read);
                    if (values.Count >= OracleRowWriter.MaxRows || 2 * chars >= OracleRowWriter.MaxBytes)
                    {
                        await SendAsync();
                    }
                }
                await SendAsync();
                return (isNumbered, highest);
            }

            private async Task TellAsync(Func<Task> call)
            {
                try
                {
                    await call();
                }
                catch (Exception ex)
                {
                    _foreignError = ex;
                    throw;
                }
            }

            private async ValueTask<bool> NextAsync(IAsyncEnumerator<string?[]> rows)
            {
                _ct.ThrowIfCancellationRequested();
                try
                {
                    return await rows.MoveNextAsync();
                }
                catch (Exception ex)
                {
                    _foreignError = ex;
                    throw;
                }
            }

            // ---- Errors ----

            private TransferValueException Refused(string?[] row, long number, int column, string problem, Exception? inner = null) => new(_source.Table, _sources, row, number, column, problem, inner);

            private Exception Explained(Exception ex) => ex switch
            {
                OracleRowRefusedException refused => Explained(refused),
                OracleDatabaseException or OracleGuardedTransaction.NotConfirmedException => new InvalidScriptException("The connection to the target server broke during the copy.", ex),
                TimeoutException => new InvalidScriptException("The target server didn't answer in time.", ex),
                OracleStatementException refused => new InvalidScriptException(_fill.Named(refused.Message), refused),
                _ => ex
            };

            // Oracle names the row, and often the column; a key or a check constraint by its own name.
            private InvalidScriptException Explained(OracleRowRefusedException refused)
            {
                var text = _fill.Named(refused.Message);
                var column = _columns.ToList().FindIndex(column => column.Target.Name == refused.Column);
                var place = (int)(refused.Row - _sent - 1);
                return column >= 0 && place < _waiting.Count ? Refused(_waiting[place], refused.Row, column, text, refused)
                    : new InvalidScriptException(string.Create(CultureInfo.InvariantCulture, $"Row {refused.Row}: {Sentence(text)}"), refused);
            }

            private static string Sentence(string text) => text.EndsWith('.') ? text : text + ".";
        }
    }
}
