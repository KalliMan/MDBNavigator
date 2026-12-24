using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using MDBNavigator.Providers.Abstractions.TableImport;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Data.Common;
using System.Globalization;

namespace MDBNavigator.Providers.SqlServer
{
    // Writes the rows of a file into a table: checks the request against the database, and SqlServerStagedRows does the rest.
    internal sealed class SqlServerTableImporter : ITableImporter
    {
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

        // The rows take the same way as Import's, up to the temporary tables, so a script never has a value that Import would
        // refuse. Nothing is written to the database.
        public async Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default)
        {
            try
            {
                var target = await CheckTargetAsync(spec, ct);
                var texts = new List<string?[]>(rows.Count);
                await Staged(target).StageAsync(rows.ToAsyncEnumerable(), Refused(target), texts, ct);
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
                var staged = Staged(target);
                var count = await staged.StageAsync(rows, Refused(target), null, ct);
                await staged.WriteAsync(count, ct);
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

        private SqlServerStagedRows Staged(SqlServerImportTarget target)
            => new(_connection, target, _lockTimeoutMilliseconds, message => new TableImportFailedException(null, null, message, null));

        // The value stays out of the message, which can reach the log.
        private static Func<int, int, string, string?, Exception> Refused(SqlServerImportTarget target)
            => (row, column, problem, value) => new TableImportFailedException(row, target.Columns[column].Target.Name, problem + ".") { Value = value };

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

            var place = await SqlServerNewTable.ReadAsync(_connection, spec.Schema, spec.Table, ct);
            if (!place.HasSchema)
            {
                throw new InvalidScriptException($"Schema {spec.Schema} does not exist in {_connection.Database}.");
            }
            if (place.IsTaken)
            {
                throw new InvalidScriptException(
                    $"Something named {spec.Schema}.{spec.Table} already exists in {_connection.Database}. Choose another name, or add the rows to it if it is a table.");
            }

            if (await SqlServerNewTable.SameNamesAsync(_connection, spec.Columns.Select(column => column.Name).ToList(), ct) is var (one, other))
            {
                throw new InvalidScriptException($"The column names {one} and {other} are the same name in {_connection.Database}.");
            }

            return new SqlServerImportTarget(spec.Schema, spec.Table, spec.Columns.Select(column => new SqlServerImportColumn(column.Name,
                column.Type ?? throw new InvalidOperationException($"Column {column.Name} has no type."))).ToList(), null, place.HasDatabaseTriggers);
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
    }
}
