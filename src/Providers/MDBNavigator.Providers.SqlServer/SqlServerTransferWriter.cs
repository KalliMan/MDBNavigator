using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.SqlServer
{
    // Writes a table of another database type into this client's database. What it becomes here is worked out first
    // (SqlServerTransferSql). The rows go the way of an import (SqlServerStagedRows): as text into temporary tables, and from
    // there into the table with one INSERT, in one transaction with the new table and its key.
    // Stop: the source's rows end at once (Copy.EndSourceAsync), and then the rest gets as long as a copy within SQL Server
    // (SqlServerCopyState). While the source is read, nothing has been written that would have to be undone.
    internal sealed class SqlServerTransferWriter : ITableTransferWriter
    {
        // How often onProgress is called; the caller thins it out (TableCopyLimits.ProgressIntervalMs).
        private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

        // As SQL Server's copy: whoever waits for another session's lock has Stop.
        private const int NoLockTimeout = -1;

        // A query of its own, so that the one that Edit Data and Import CSV share stays as it is. Without sys.sequences: for
        // that the server reads the list of all objects, and waits there for everyone who is making or changing a table (tried).
        private const string DefaultsSql = @"
SELECT c.name, f.definition
FROM sys.columns c
JOIN sys.default_constraints f ON f.object_id = c.default_object_id
WHERE c.object_id = (SELECT o.object_id FROM sys.tables o JOIN sys.schemas s ON s.schema_id = o.schema_id WHERE s.name = @schema AND o.name = @table)
  AND f.definition IS NOT NULL;";

        private readonly SqlServerClient _client;
        private readonly SqlConnection _connection;

        public SqlServerTransferWriter(SqlServerClient client, SqlConnection connection)
        {
            _client = client;
            _connection = connection;
        }

        public async Task<TransferReview> Review(SharedTable table, TableCopySpec spec, CancellationToken ct = default)
            => (await PlanAsync(_connection, table, spec, ct)).Review;

        public async Task<TableCopyResult> Write(ITableTransferSource source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
        {
            var copy = new Copy(_connection, source, spec, onStarted, onProgress, ct);
            var work = Task.Run(copy.RunAsync, CancellationToken.None);
            return await copy.State.WaitAsync(work, [_client], ct, copy.SourceEnds);
        }

        // Reads the catalog and writes nothing.
        private static async Task<SqlServerTransferPlan> PlanAsync(SqlConnection connection, SharedTable table, TableCopySpec spec, CancellationToken ct)
        {
            if (spec.Mode == TableCopyMode.Append)
            {
                var target = await SqlServerTableEditor.ReadTableAsync(connection, spec.TargetSchema, spec.TargetTable, ct);
                // A login that may not see a default gets NULL for it, and so no remark about it.
                var defaults = await connection.QueryAsync<(string Column, string Default)>(SqlServerCommands.Command(DefaultsSql, new { schema = spec.TargetSchema, table = spec.TargetTable }, ct));
                return SqlServerTransferSql.Append(table, target, defaults.ToDictionary(column => column.Column, column => column.Default, StringComparer.Ordinal));
            }
            var place = await SqlServerNewTable.ReadAsync(connection, spec.TargetSchema, spec.TargetTable, ct);
            // More columns than a table can have are refused without asking: each name is a parameter, and a command takes 2,100.
            var sameNames = table.Columns.Count is > 0 and <= SqlServerImportTarget.MaxColumns
                ? await SqlServerNewTable.SameNamesAsync(connection, table.Columns.Select(column => column.Name).ToList(), ct) : null;
            return SqlServerTransferSql.Create(table, spec.TargetSchema, spec.TargetTable, connection.Database, place, sameNames);
        }

        // One copy and its state.
        private sealed class Copy
        {
            private readonly SqlConnection _connection;
            private readonly ITableTransferSource _source;
            private readonly TableCopySpec _spec;
            private readonly Func<TableCopyStarted, Task> _onStarted;
            private readonly Func<long, Task> _onProgress;
            // The user's Stop, and with it a stop of the copy's own (WithProgressAsync).
            private readonly CancellationToken _userCt;
            private readonly CancellationTokenSource _stop;
            private readonly CancellationToken _ct;
            // Held by whoever uses _reader: the rows' own loop, or the end of the source.
            private readonly SemaphoreSlim _reading = new(1);
            private readonly TaskCompletionSource _sourceEnds = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private IAsyncEnumerator<string?[]>? _reader;
            private SqlServerTransferPlan _plan = null!;
            private IReadOnlyList<SharedColumn> _columns = [];
            // The last row that the source gave, as it gave it, and its number.
            private string?[]? _row;
            private int _rows;

            public Copy(SqlConnection connection, ITableTransferSource source, TableCopySpec spec,
                Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct)
            {
                _connection = connection;
                _source = source;
                _spec = spec;
                _onStarted = onStarted;
                _onProgress = onProgress;
                _userCt = ct;
                _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _ct = _stop.Token;
            }

            public SqlServerCopyState State { get; } = new();

            // Completes when nothing here will use the source any more. The caller disposes it when Write returns.
            public Task SourceEnds => _sourceEnds.Task;

            public async Task<TableCopyResult> RunAsync()
            {
                // Not left to the rows' loop: that may be waiting for this server, which doesn't answer.
                await using var stopped = _userCt.Register(() => Task.Run(EndSourceAsync));
                try
                {
                    _plan = await PlanAsync(_connection, _source.Table, _spec, _ct);
                    if (_plan.Review.Blocker is { } blocker)
                    {
                        throw new InvalidScriptException(blocker);
                    }
                    _columns = _plan.Columns.Select(column => column.Source).ToList();

                    await _onStarted(new TableCopyStarted { EstimatedRows = _source.Table.EstimatedRows, SkippedColumns = _plan.Review.SkippedColumns });
                    var count = await WithProgressAsync(CopyAsync());
                    return new TableCopyResult { RowsCopied = count, SkippedColumns = _plan.Review.SkippedColumns, Notes = _plan.Review.Notes(_source.RowRemarks) };
                }
                // Whatever a stopped command throws. Not when rows may have stayed: the user must know that.
                catch (Exception ex) when (_userCt.IsCancellationRequested && ex is not (ChangesKeptException or OperationCanceledException))
                {
                    throw new OperationCanceledException("The copy was stopped.", ex, _userCt);
                }
                catch (Exception ex) when (IsBroken(ex))
                {
                    // SqlBulkCopy and SqlClient throw an InvalidOperationException ("Cannot access destination table
                    // '#mdbnavigator_import_0'.") when the connection broke under them; the cause is its inner exception.
                    throw new InvalidScriptException($"The connection to the target server broke during the copy. {(ex is SqlException ? ex : ex.InnerException ?? ex).Message}", ex);
                }
                finally
                {
                    await EndSourceAsync();
                    // The connection is closed instead of pooled, and with it go the temporary tables and their space, IDENTITY_INSERT
                    // and the other options.
                    SqlConnection.ClearPool(_connection);
                    _stop.Dispose();
                }
            }

            private async Task<int> CopyAsync()
            {
                var staged = new SqlServerStagedRows(_connection, _plan.Target, NoLockTimeout, message => new InvalidScriptException(message));
                var count = await staged.StageAsync(ReadRowsAsync(_ct), Refused, null, _ct);
                // Only from here on: before, no trigger can run, and a stopped copy can be left alone.
                State.HasTriggers = _plan.Target.HasTriggers;
                await staged.WriteAsync(count, _ct, () =>
                {
                    if (!State.TrySave())
                    {
                        throw new OperationCanceledException(_ct);
                    }
                });
                return count;
            }

            // The source's rows, as Import CSV takes them.
            private async IAsyncEnumerable<string?[]> ReadRowsAsync([EnumeratorCancellation] CancellationToken ct)
            {
                _reader = _source.ReadRows(_columns, ct).GetAsyncEnumerator(ct);
                try
                {
                    while (await NextAsync(ct) is { } row)
                    {
                        if (_rows == int.MaxValue)
                        {
                            throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture, $"A copy into SQL Server from another database type takes at most {int.MaxValue:N0} rows."));
                        }
                        _row = row;
                        Volatile.Write(ref _rows, _rows + 1);
                        var values = new string?[row.Length];
                        for (var i = 0; i < values.Length; i++)
                        {
                            (values[i], var problem) = _plan.Columns[i].ToImport(row[i]);
                            if (problem is not null)
                            {
                                throw Refused(_rows, i, problem, row[i]);
                            }
                        }
                        yield return values;
                    }
                }
                finally
                {
                    await EndSourceAsync();
                }
            }

            // The source's next row, or null after the last.
            private async ValueTask<string?[]?> NextAsync(CancellationToken ct)
            {
                await _reading.WaitAsync(ct);
                try
                {
                    // Stopped, and the source has ended (EndSourceAsync).
                    ct.ThrowIfCancellationRequested();
                    return await _reader!.MoveNextAsync() ? _reader.Current : null;
                }
                finally
                {
                    _reading.Release();
                }
            }

            // After the last row, an error or a Stop. A read that is under way ends by itself soon after the Stop.
            private async Task EndSourceAsync()
            {
                await _reading.WaitAsync();
                try
                {
                    if (_reader is { } reader)
                    {
                        _reader = null;
                        await reader.DisposeAsync();
                    }
                }
                finally
                {
                    _sourceEnds.TrySetResult();
                    _reading.Release();
                }
            }

            // Of a row that is gone, because only the server saw the problem after all rows were there, the value is still known.
            private TransferValueException Refused(int row, int column, string problem, string? value)
            {
                var values = _row;
                if (row != _rows)
                {
                    values = new string?[_columns.Count];
                    values[column] = value;
                }
                return new TransferValueException(_source.Table, _columns, values, row, column, problem);
            }

            private async Task<int> WithProgressAsync(Task<int> work)
            {
                while (await Task.WhenAny(work, Task.Delay(ProgressInterval)) != work)
                {
                    // Not after Stop: the answer may be on its way already.
                    if (!_ct.IsCancellationRequested)
                    {
                        try
                        {
                            await _onProgress(Volatile.Read(ref _rows));
                        }
                        catch (Exception)
                        {
                            // The caller's error ends the copy, which must not go on reading and writing behind the caller's back.
                            await _stop.CancelAsync();
                            await Task.WhenAny(work);
                            // Unless the rows are saved by then, or may be: that is what the user must know.
                            if (work.IsCompletedSuccessfully || work.Exception?.InnerException is ChangesKeptException)
                            {
                                break;
                            }
                            throw;
                        }
                    }
                }
                return await work;
            }

            // Whether the error is that this connection broke. The source's own errors are none of SqlClient's and pass as they are.
            private bool IsBroken(Exception ex)
                => ex is SqlException { Class: >= 20 } || (ex is SqlException or InvalidOperationException && _connection.State != ConnectionState.Open);
        }
    }
}
