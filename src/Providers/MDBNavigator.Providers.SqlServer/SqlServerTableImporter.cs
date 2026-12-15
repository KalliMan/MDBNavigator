using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using MDBNavigator.Providers.Abstractions.TableImport;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Data.Common;
using System.Globalization;

namespace MDBNavigator.Providers.SqlServer
{
    // Writes the rows of a file into a table, in two parts:
    // 1. While the file arrives, every value is read (SqlServerImportColumn) and its row goes, as text, into temporary tables
    //    of this connection. A value that its column wouldn't hold exactly ends the import here, with its row and column.
    // 2. When the whole file is there, one transaction makes the table, or takes the existing one, and one INSERT ... SELECT
    //    writes all rows; the server converts the texts, as it does for the script.
    // So the user's table isn't touched, or locked, before the last row was read: a Stop, a bad row or a file that ends early
    // can't leave anything there. (SqlBulkCopy straight into the table would convert values by .NET's rules, and hold the
    // table's locks for as long as the upload takes.)
    internal sealed class SqlServerTableImporter : ITableImporter
    {
        // How much of the file is held in memory at a time: whichever comes first.
        private const int BatchRows = 5_000;
        private const int BatchValues = 500_000;
        private const int BatchChars = 4 * 1024 * 1024;

        // How long the writing transaction waits for a lock that someone else holds. The dialog has no Stop for it (the whole
        // file is sent by then), so without a limit an import behind a long transaction would wait for as long as that lasts.
        private const int LockTimeoutMilliseconds = 30_000;
        // SQL Server: "Lock request time out period exceeded."
        private const int LockTimeoutError = 1222;

        private readonly SqlConnection _connection;
        private readonly int _lockTimeoutMilliseconds;

        public SqlServerTableImporter(SqlConnection connection, int lockTimeoutMilliseconds = LockTimeoutMilliseconds)
        {
            _connection = connection;
            _lockTimeoutMilliseconds = lockTimeoutMilliseconds;
        }

        // TRY_CONVERT says no to more than a value that isn't well-formed: a DTD, and a declaration that names an encoding
        // (<?xml version="1.0" encoding="utf-8"?>), which the value's text, being Unicode, can't switch to.
        internal const string XmlProblem = "SQL Server can't read it as XML (it must be well-formed, without a DTD, and its declaration can't name an encoding like utf-8)";

        // Any kind of object blocks the name. A trigger of the database can run when the table is made.
        private const string NewTableSql = @"
SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.schemas WHERE name = @schema) THEN 1 ELSE 0 END AS bit) AS HasSchema,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id WHERE s.name = @schema AND o.name = @table) THEN 1 ELSE 0 END AS bit) AS IsTaken,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.triggers WHERE parent_class = 0 AND is_disabled = 0) THEN 1 ELSE 0 END AS bit) AS HasDatabaseTriggers;";

        // The rows take the same way as Import's, up to the temporary tables, so a script never has a value that Import would
        // refuse. Nothing is written to the database.
        public async Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default)
        {
            try
            {
                var target = await CheckTargetAsync(spec, ct);
                var texts = new List<string?[]>(rows.Count);
                await StageAsync(target, rows.ToAsyncEnumerable(), texts, ct);
                return target.Script(texts, moreRows);
            }
            finally
            {
                SqlConnection.ClearPool(_connection);
            }
        }

        public async Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default)
        {
            try
            {
                var target = await CheckTargetAsync(spec, ct);
                var count = await StageAsync(target, rows, null, ct);
                await WriteAsync(target, count, ct);
                return count;
            }
            // What the server says, or a connection that broke (SqlClient then also throws InvalidOperationException), is told
            // apart from a problem with the file or the request, which passes through as it is.
            catch (Exception ex) when (ex is DbException || (ex is InvalidOperationException && _connection.State != ConnectionState.Open))
            {
                ct.ThrowIfCancellationRequested();
                throw new TableImportFailedException(null, null, Describe(ex), ex);
            }
            finally
            {
                // The connection is closed instead of pooled, and with it go the temporary tables and their space, IDENTITY_INSERT
                // and the other options.
                SqlConnection.ClearPool(_connection);
            }
        }

        // What the user is told about a failure of the server or the connection. No value of the file is in it.
        private static string Describe(Exception ex)
        {
            if (ex is SqlException sql && sql.Errors.Cast<SqlError>().Any(error => error.Number == LockTimeoutError))
            {
                return "A table or row that the import needs is locked by another session, and it was not free in time. Try again when it is free.";
            }
            // Not what the server said: SqlBulkCopy and SqlClient throw an InvalidOperationException ("Cannot access destination
            // table '#mdbnavigator_import_0'.") when the connection broke under them; the cause is its inner exception.
            return ex is DbException ? new SqlServerErrorDescriber().Describe(ex)
                : "The connection to SQL Server broke: " + new SqlServerErrorDescriber().Describe(ex.InnerException ?? ex);
        }

        // ---- The target ----

        private async Task<SqlServerImportTarget> CheckTargetAsync(TableImportSpec spec, CancellationToken ct)
        {
            if (spec.Columns.Count > SqlServerImportTarget.MaxColumns)
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                    $"A table can have at most {SqlServerImportTarget.MaxColumns:N0} columns in SQL Server, and {spec.Columns.Count:N0} were chosen."));
            }
            return spec.Mode == TableImportMode.Create ? await CheckNewAsync(spec, ct) : await CheckExistingAsync(spec, ct);
        }

        private async Task<SqlServerImportTarget> CheckNewAsync(TableImportSpec spec, CancellationToken ct)
        {
            if (spec.Table.StartsWith('#'))
            {
                throw new InvalidScriptException("A name that begins with # makes a temporary table, which would be gone right after the import.");
            }

            var (hasSchema, isTaken, hasTriggers) = await _connection.QuerySingleAsync<(bool, bool, bool)>(SqlServerCommands.Command(NewTableSql, new { schema = spec.Schema, table = spec.Table }, ct));
            if (!hasSchema)
            {
                throw new InvalidScriptException($"Schema {spec.Schema} does not exist in {_connection.Database}.");
            }
            if (isTaken)
            {
                throw new InvalidScriptException(
                    $"Something named {spec.Schema}.{spec.Table} already exists in {_connection.Database}. Choose another name, or add the rows to it if it is a table.");
            }

            // Whether Name and name are the same is for the database to say.
            var names = new DynamicParameters();
            for (var i = 0; i < spec.Columns.Count; i++)
            {
                names.Add($"p{i}", spec.Columns[i].Name);
            }
            var (one, other) = await _connection.QueryFirstOrDefaultAsync<(string?, string?)>(SqlServerCommands.Command(
                "SELECT MIN(x COLLATE Latin1_General_BIN2), MAX(x COLLATE Latin1_General_BIN2) FROM (VALUES "
                + $"{string.Join(", ", spec.Columns.Select((_, i) => $"(@p{i})"))}) AS names (x) GROUP BY x COLLATE CATALOG_DEFAULT HAVING COUNT(*) > 1;", names, ct));
            if (one is not null)
            {
                throw new InvalidScriptException($"The column names {one} and {other} are the same name in {_connection.Database}.");
            }

            return new SqlServerImportTarget(spec.Schema, spec.Table, spec.Columns.Select(column => new SqlServerImportColumn(column.Name,
                column.Type ?? throw new InvalidOperationException($"Column {column.Name} has no type."))).ToList(), null, hasTriggers);
        }

        private async Task<SqlServerImportTarget> CheckExistingAsync(TableImportSpec spec, CancellationToken ct)
        {
            var table = await SqlServerTableEditor.ReadTableAsync(_connection, spec.Schema, spec.Table, ct);
            var name = $"{spec.Schema}.{spec.Table}";
            if (table.HasInsteadOfTriggers)
            {
                throw new InvalidScriptException($"Table {name} has a trigger that runs instead of an INSERT and decides what is stored, so an import couldn't say which rows are there.");
            }

            var columns = new List<SqlServerImportColumn>(spec.Columns.Count);
            foreach (var wanted in spec.Columns)
            {
                if (!table.ByName.TryGetValue(wanted.Name, out var column))
                {
                    throw new InvalidScriptException($"Table {name} has no column named {wanted.Name}.");
                }
                // timestamp is rowversion's name in the catalog.
                if (column.Column.ReadOnly == ColumnReadOnlyReason.Generated || column.BaseType == "timestamp")
                {
                    throw new InvalidScriptException($"Column {wanted.Name} is generated, so its values can't be imported.");
                }
                if (column.Kind is SqlServerEditKind.Encrypted or SqlServerEditKind.HierarchyId or SqlServerEditKind.ClrBytes or SqlServerEditKind.Variant or SqlServerEditKind.Other)
                {
                    throw new InvalidScriptException(column.Kind == SqlServerEditKind.Encrypted ? $"Column {wanted.Name} is encrypted, so its values can't be imported."
                        : $"Column {wanted.Name} has the type {column.Column.DataTypeName}, whose values can't be imported from a file.");
                }
                if (column.HasXmlSchema)
                {
                    throw new InvalidScriptException($"Column {wanted.Name} has an XML schema, and SQL Server rewrites values by it, so they can't be imported exactly.");
                }
                columns.Add(new SqlServerImportColumn(column));
            }
            // Said before the file is sent, not after it.
            if (table.Columns.FirstOrDefault(column => !column.Column.IsNullable && !column.Column.HasDefault && columns.All(wanted => wanted.Target != column)) is { } missing)
            {
                throw new InvalidScriptException($"Column {missing.Name} of {name} takes no NULL and has no default, so a column of the file must go into it.");
            }
            return new SqlServerImportTarget(spec.Schema, spec.Table, columns, table);
        }

        // ---- The rows, as they arrive ----

        // Returns how many there are. texts: gets what Read made of the values, for the script.
        private async Task<int> StageAsync(SqlServerImportTarget target, IAsyncEnumerable<string?[]> rows, List<string?[]>? texts, CancellationToken ct)
        {
            await using (var command = new SqlCommand(target.CreateStaging(), _connection))
            {
                await command.ExecuteNonQueryAsync(ct);
            }

            var columns = target.Columns;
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
                        throw Refused(count, columns[i], problem, values[i]);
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
                    await StageBatchAsync(target, batch, count, ct);
                    batch.Clear();
                    chars = 0;
                }
            }
            await StageBatchAsync(target, batch, count, ct);

            if (target.FindProblem(toCheck) is { } sql)
            {
                await using var command = new SqlCommand(sql, _connection) { CommandTimeout = 0 };
                await using var reader = await command.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    var column = columns[reader.GetInt32(1)];
                    throw Refused(reader.GetInt32(0), column, column.Target.Kind == SqlServerEditKind.Xml ? XmlProblem
                        : SqlServerEditValue.CodePageProblem(column.Target, reader.GetInt32(3), reader.GetInt32(4) == 1)!, reader.GetString(2));
                }
            }
            return count;
        }

        // lastRow: the number of the batch's last row.
        private async Task StageBatchAsync(SqlServerImportTarget target, List<string?[]> batch, int lastRow, CancellationToken ct)
        {
            for (var table = 0; table < target.StagingTables && batch.Count > 0; table++)
            {
                var (first, width) = target.StagedColumns(table);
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

        // The value stays out of the message, which can reach the log.
        private static TableImportFailedException Refused(long row, SqlServerImportColumn column, string problem, string? value)
            => new(row, column.Target.Name, problem + ".") { Value = value };

        // ---- The table ----

        private async Task WriteAsync(SqlServerImportTarget target, int count, CancellationToken ct)
        {
            // No time limit for the commit and the rollback: they take as long as the rows need.
            var transaction = new SqlServerGuardedTransaction(_connection, endTimeoutSeconds: 0);
            var isSaving = false;
            try
            {
                await SetLockTimeoutAsync(_lockTimeoutMilliseconds, ct);
                await transaction.BeginAsync(ct);
                if (target.IsNew)
                {
                    await transaction.RunAsync(target.CreateTable(), [], 0, ct);
                }
                // Not without rows: a trigger would run for nothing.
                if (count > 0)
                {
                    var (rows, isIntact) = await transaction.RunAsync(target.InsertStaged(), [], 0, ct);
                    if (!isIntact)
                    {
                        throw Failed($"A trigger of {target.Name} rolled the import back.");
                    }
                    if (rows != count)
                    {
                        throw Failed(SqlServerImportTarget.NotTaken(string.Create(CultureInfo.InvariantCulture, $"{count - rows:N0} of the {count:N0} rows")) + ".");
                    }
                }
                // Someone may have changed the table while the file came, and a narrower decimal has then rounded the values just
                // now. The lock of the rows keeps it from changing any more.
                if (!target.IsNew && !target.IsStill(await SqlServerTableEditor.ReadTableAsync(_connection, target.Schema, target.Table, ct, timeout: 0)))
                {
                    throw Failed($"Someone changed the definition of {target.Name} during the import. Try again.");
                }
                ct.ThrowIfCancellationRequested();
                isSaving = true;
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                var mayBeSaved = await transaction.UndoAsync();
                // A server that doesn't answer has rolled back or will, unless the commit was on its way, or a trigger committed.
                // The marker says so for certain (WasCommitted), also for a trigger that nobody looked for: one that was made
                // during the upload, one of the server, or one that the login may not see.
                if (mayBeSaved && (isSaving || target.HasTriggers || transaction.WasCommitted))
                {
                    var look = $"Look at {target.Name} before you import again: ";
                    // Whose trigger, when it is known: of the table, or of the database for a new table. Otherwise only that one ran.
                    var trigger = "A trigger" + (!target.HasTriggers ? "" : target.IsNew ? " of the database" : $" of {target.Name}");
                    throw new ChangesKeptException(!isSaving && target.IsNew
                        ? $"{trigger} may have saved the new table before the import was checked, so it isn't known whether it is there. {look}it may be there without its rows."
                        : (isSaving ? "The connection to SQL Server broke while the rows were being saved" : $"{trigger} may have saved the rows before the import was checked")
                            + $", so it isn't known whether they are there. {look}"
                            + (target.IsNew ? "if the table is there, it is complete." : Either(count)), ex);
                }
                throw;
            }
            finally
            {
                // The connection isn't pooled afterwards (ClearPool), but the setting is taken off all the same, in every outcome.
                await SetLockTimeoutAsync(-1, CancellationToken.None);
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

        private static TableImportFailedException Failed(string message) => new(null, null, message, null);
    }
}
