using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Globalization;

namespace MDBNavigator.Providers.SqlServer
{
    // Puts rows into a table, all or nothing, for a CSV import (SqlServerTableImporter) and for a copy from another database
    // type (SqlServerTransferWriter). In two parts:
    // 1. While the rows arrive, every value is read (SqlServerImportColumn) and its row goes, as text, into temporary tables
    //    of this connection. A value that its column wouldn't hold exactly ends it here, with its row and column.
    // 2. When all rows are there, one transaction makes the table, or takes the existing one, and one INSERT ... SELECT
    //    writes all rows; the server converts the texts, as it does for the import's script. A new table's key comes last.
    // So the user's table isn't touched, or locked, before the last row was read: a Stop, a bad row or rows that end early
    // can't leave anything there. (SqlBulkCopy straight into the table would convert values by .NET's rules, and hold the
    // table's locks for as long as the rows take to come.)
    // The temporary tables are the connection's: whoever uses this closes it afterwards (ClearPool).
    internal sealed class SqlServerStagedRows
    {
        // How many rows are held in memory at a time: whichever comes first.
        private const int BatchRows = 5_000;
        private const int BatchValues = 500_000;
        private const int BatchChars = 4 * 1024 * 1024;

        private readonly SqlConnection _connection;
        private readonly SqlServerImportTarget _target;
        private readonly int _lockTimeoutMilliseconds;
        private readonly Func<string, Exception> _failed;

        // lockTimeoutMilliseconds: how long the writing transaction waits for a lock that someone else holds; -1 for ever.
        // failed: makes the exception for what the server did without an error of its own, from a sentence for the user.
        internal SqlServerStagedRows(SqlConnection connection, SqlServerImportTarget target, int lockTimeoutMilliseconds, Func<string, Exception> failed)
        {
            _connection = connection;
            _target = target;
            _lockTimeoutMilliseconds = lockTimeoutMilliseconds;
            _failed = failed;
        }

        // ---- The rows, as they arrive ----

        // Returns how many there are. refused: makes the exception for a value that its column can't hold, from the row's number
        // (from 1), the column's place, the problem and the value (its beginning, when only the server saw the problem).
        // texts: gets what Read made of the values, for the import's script.
        internal async Task<int> StageAsync(IAsyncEnumerable<string?[]> rows, Func<int, int, string, string?, Exception> refused, List<string?[]>? texts, CancellationToken ct)
        {
            await using (var command = new SqlCommand(_target.CreateStaging(), _connection))
            {
                await command.ExecuteNonQueryAsync(ct);
            }

            var columns = _target.Columns;
            var toCheck = new SortedSet<int>();
            var batch = new List<string?[]>(BatchRows);
            var chars = 0;
            var count = 0;
            await foreach (var values in rows.WithCancellation(ct))
            {
                count = checked(count + 1);
                var row = new string?[columns.Count];
                for (var i = 0; i < row.Length; i++)
                {
                    var (text, problem) = columns[i].Read(values[i]);
                    if (problem is not null)
                    {
                        throw refused(count, i, problem, values[i]);
                    }
                    row[i] = text;
                    if (text is not null)
                    {
                        chars += text.Length;
                        if (columns[i].Target.Kind == SqlServerEditKind.Xml || SqlServerEditValue.NeedsCodePageCheck(columns[i].Target, text))
                        {
                            toCheck.Add(i);
                        }
                    }
                }
                texts?.Add(row);
                batch.Add(row);
                if (batch.Count == BatchRows || batch.Count * row.Length >= BatchValues || chars >= BatchChars)
                {
                    await StageBatchAsync(batch, count, ct);
                    batch.Clear();
                    chars = 0;
                }
            }
            await StageBatchAsync(batch, count, ct);

            if (_target.FindProblem(toCheck) is { } sql)
            {
                await using var command = new SqlCommand(sql, _connection) { CommandTimeout = 0 };
                await using var reader = await command.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    var column = columns[reader.GetInt32(1)];
                    throw refused(reader.GetInt32(0), reader.GetInt32(1), column.Target.Kind == SqlServerEditKind.Xml ? SqlServerTableImporter.XmlProblem
                        : SqlServerEditValue.CodePageProblem(column.Target, reader.GetInt32(3), reader.GetInt32(4) == 1)!, reader.GetString(2));
                }
            }
            return count;
        }

        // lastRow: the number of the batch's last row.
        private async Task StageBatchAsync(List<string?[]> batch, int lastRow, CancellationToken ct)
        {
            for (var table = 0; table < _target.StagingTables && batch.Count > 0; table++)
            {
                var (first, width) = _target.StagedColumns(table);
                using var data = new DataTable();
                data.Columns.Add("row", typeof(int));
                for (var i = 0; i < width; i++)
                {
                    data.Columns.Add(null, typeof(string));
                }
                data.BeginLoadData();
                for (var i = 0; i < batch.Count; i++)
                {
                    // A null in the array is NULL in the row.
                    var cells = new object?[width + 1];
                    cells[0] = lastRow - batch.Count + 1 + i;
                    Array.Copy(batch[i], first, cells, 1, width);
                    data.Rows.Add(cells);
                }

                // Column by column, in order. The table lock: nobody else sees the table.
                using var bulk = new SqlBulkCopy(_connection, SqlBulkCopyOptions.TableLock, null)
                {
                    DestinationTableName = SqlServerImportTarget.StagingTable(table), BulkCopyTimeout = 0
                };
                bulk.ColumnOrderHints.Add("row", SortOrder.Ascending);
                await bulk.WriteToServerAsync(data, ct);
            }
        }

        // ---- The table ----

        // count: what StageAsync returned. saving: runs right before the commit, after which nothing can be taken back; it may
        // throw, and then everything is undone.
        internal async Task WriteAsync(int count, CancellationToken ct, Action? saving = null)
        {
            var what = _target.Action;
            // No time limit for the commit and the rollback: they take as long as the rows need.
            var transaction = new SqlServerGuardedTransaction(_connection, endTimeoutSeconds: 0);
            var hasBegun = false;
            var isSaving = false;
            try
            {
                // Without a limit there is nothing to set: it is the server's default, and the pool resets it. Setting it would also hide
                // a connection that has just broken (SetLockTimeoutAsync), and the next command would then fail in words that don't
                // say so.
                if (_lockTimeoutMilliseconds >= 0)
                {
                    await SetLockTimeoutAsync(_lockTimeoutMilliseconds, ct);
                }
                await transaction.BeginAsync(ct);
                hasBegun = true;
                if (_target.IsNew)
                {
                    await MakeAsync(transaction, _target.CreateTable(), ct);
                }
                // Not without rows: a trigger would run for nothing.
                if (count > 0)
                {
                    var (rows, isIntact) = await transaction.RunAsync(_target.InsertStaged(), [], 0, ct);
                    if (!isIntact)
                    {
                        throw _failed($"A trigger of {_target.Name} rolled the {what} back.");
                    }
                    if (rows != count)
                    {
                        throw _failed(SqlServerImportTarget.NotTaken(string.Create(CultureInfo.InvariantCulture, $"{count - rows:N0} of the {count:N0} rows")) + ".");
                    }
                }
                if (_target.AddPrimaryKey is { } addPrimaryKey)
                {
                    // One index build instead of an index update for every row.
                    await MakeAsync(transaction, addPrimaryKey, ct);
                }
                // Someone may have changed the table while the rows came, and a narrower decimal has then rounded the values just
                // now. The lock of the rows keeps it from changing any more.
                if (!_target.IsNew && !_target.IsStill(await SqlServerTableEditor.ReadTableAsync(_connection, _target.Schema, _target.Table, ct, timeout: 0)))
                {
                    throw _failed($"Someone changed the definition of {_target.Name} during the {what}. Try again.");
                }
                ct.ThrowIfCancellationRequested();
                saving?.Invoke();
                isSaving = true;
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                var mayBeSaved = await transaction.UndoAsync();
                // A server that doesn't answer has rolled back or will, unless the commit was on its way, or a trigger committed.
                // No trigger can have run before the transaction began: then there is no marker either, and nothing was saved.
                // The marker says so for certain (WasCommitted), also for a trigger that nobody looked for: one that was made
                // while the rows came, one of the server, or one that the login may not see.
                if (mayBeSaved && (isSaving || (hasBegun && _target.HasTriggers) || transaction.WasCommitted))
                {
                    var look = $"Look at {_target.Name} before you {what} again: ";
                    // Whose trigger, when it is known: of the table, or of the database for a new table. Otherwise only that one ran.
                    var trigger = "A trigger" + (!_target.HasTriggers ? "" : _target.IsNew ? " of the database" : $" of {_target.Name}");
                    throw new ChangesKeptException(!isSaving && _target.IsNew
                        ? $"{trigger} may have saved the new table before the {what} was checked, so it isn't known whether it is there. {look}it may be there without its rows."
                        : (isSaving ? "The connection to SQL Server broke while the rows were being saved" : $"{trigger} may have saved the rows before the {what} was checked")
                            + $", so it isn't known whether they are there. {look}"
                            + (_target.IsNew ? "if the table is there, it is complete." : Either(count)), ex);
                }
                throw;
            }
            finally
            {
                // The connection isn't pooled afterwards (ClearPool), but the setting is taken off all the same, in every outcome.
                await SetLockTimeoutAsync(-1, CancellationToken.None);
            }
        }

        // A trigger of the database can undo a new table without an error, and begin as many transactions as there were. Without
        // rows nothing after it would fail.
        private async Task MakeAsync(SqlServerGuardedTransaction transaction, string sql, CancellationToken ct)
        {
            if (!(await transaction.RunAsync(sql, [], 0, ct)).Intact)
            {
                throw _failed($"A trigger of the database rolled the {_target.Action} back.");
            }
        }

        // SET LOCK_TIMEOUT is for the session: -1 waits for ever, as the server does by default. A connection that broke can't
        // be asked, and needn't be.
        private async Task SetLockTimeoutAsync(int milliseconds, CancellationToken ct)
        {
            try
            {
                await using var command = new SqlCommand(string.Create(CultureInfo.InvariantCulture, $"SET LOCK_TIMEOUT {milliseconds};"), _connection) { CommandTimeout = 5 };
                await command.ExecuteNonQueryAsync(ct);
            }
            catch (Exception) when (milliseconds < 0)
            {
            }
        }

        private static string Either(int count)
            => count == 1 ? "either the row was added, or it wasn't." : string.Create(CultureInfo.InvariantCulture, $"either all {count:N0} rows were added, or none.");
    }
}
