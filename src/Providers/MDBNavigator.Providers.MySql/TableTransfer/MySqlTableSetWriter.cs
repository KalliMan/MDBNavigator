using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MySqlConnector;
using System.Data;
using System.Globalization;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // The foreign keys of tables that a copy fills, and the deletion of their rows before a copy that replaces them. The session
    // and the rollback as MySqlTableFill.
    internal sealed class MySqlTableSetWriter : ITableSetWriter
    {
        // ER_WARNING_NOT_COMPLETE_ROLLBACK, as in MySqlTableFill.
        private const int NotCompleteRollback = 1196;

        // Not DISTINCT here: MariaDB compares these names without case, and Film and film can be two tables.
        private const string KeysSql = @"
SELECT TABLE_SCHEMA AS FromSchema, TABLE_NAME AS FromTable, REFERENCED_TABLE_SCHEMA AS ToSchema, REFERENCED_TABLE_NAME AS ToTable
FROM information_schema.KEY_COLUMN_USAGE
WHERE REFERENCED_TABLE_NAME IS NOT NULL AND (TABLE_SCHEMA = DATABASE() OR REFERENCED_TABLE_SCHEMA = DATABASE())";

        private readonly MySqlClient _client;
        private readonly MySqlConnection _connection;

        public MySqlTableSetWriter(MySqlClient client)
        {
            _client = client;
            _connection = client.Connection;
        }

        public async Task<TableSetKeys> ReadKeys(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            var ignoreCase = await _connection.ExecuteScalarAsync<long>(MySqlCommands.Command("SELECT @@lower_case_table_names", ct: ct)) != 0;
            var keys = await _connection.QueryAsync<KeyRow>(MySqlCommands.Command(KeysSql, ct: ct));

            var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var picked = tables.ToHashSet(comparer);
            bool IsPicked(string keySchema, string table) => comparer.Equals(keySchema, schema) && picked.Contains(table);
            return new TableSetKeys
            {
                IgnoreCase = ignoreCase,
                Keys = keys.Where(key => IsPicked(key.FromSchema, key.FromTable) || IsPicked(key.ToSchema, key.ToTable))
                    .Select(key => new TableSetKey(key.FromSchema, key.FromTable, key.ToSchema, key.ToTable))
                    // A key of several columns is there once for each.
                    .Distinct()
                    .ToList()
            };
        }

        public async Task Empty(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            MySqlTableCopier.CheckSchema(_client, schema);
            var keys = await ReadKeys(schema, tables, ct);
            var comparer = keys.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var toItself = keys.Keys.Where(key => comparer.Equals(key.FromSchema, key.ToSchema) && comparer.Equals(key.FromTable, key.ToTable))
                .Select(key => key.FromTable)
                .ToHashSet(comparer);

            // sql_safe_updates would refuse a DELETE without WHERE.
            await ExecuteAsync(_client.Server.AllRowsSql, 0, ct);
            await ExecuteAsync(string.Create(CultureInfo.InvariantCulture,
                $"SET SESSION foreign_key_checks = 1, sql_safe_updates = 0, lock_wait_timeout = {MySqlTableFill.LockWait}, wait_timeout = {MySqlTableFill.IdleSeconds}{(_client.Server.IsMariaDb ? $", {MySqlTableFill.NoIdleLimits}" : "")}"), 0, ct);

            await ExecuteAsync("START TRANSACTION", 0, ct);
            try
            {
                // All of them are read before the first row goes, and the reading keeps their definitions as they are until the end.
                var deletions = new List<(string Table, string Sql)>();
                foreach (var table in tables)
                {
                    var read = await MySqlCopyCatalog.ReadTableAsync(_connection, _client.Server, table, isSource: false, ct)
                        ?? throw new DatabaseObjectNotFoundException($"Table {table} was not found in {_connection.Database}.");
                    if (!read.CanRollBack)
                    {
                        throw new InvalidScriptException($"The table {table} uses the storage engine {read.Info.Engine}, which can't undo a deletion. Nothing was deleted.");
                    }
                    // InnoDB checks a key row by row, so a row has to go before the one it points to. Later rows point to earlier ones.
                    var order = toItself.Contains(table) && read.Definition.PrimaryKey.Count > 0
                        ? " ORDER BY " + string.Join(", ", read.Definition.PrimaryKey.Select(part => $"{Quote(part.Name)} DESC"))
                        : "";
                    deletions.Add((table, $"DELETE FROM {Quote(table)}{order}"));
                }

                foreach (var (table, sql) in deletions)
                {
                    await ExecuteAsync(sql, 0, ct);
                    // A trigger can keep rows without an error.
                    await using var check = new MySqlCommand($"SELECT EXISTS (SELECT 1 FROM {Quote(table)})", _connection) { CommandTimeout = 0 };
                    if (Convert.ToInt64(await check.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) != 0)
                    {
                        throw new InvalidScriptException(TableSetMessages.RowsStayed(table));
                    }
                }

                // The last moment to stop.
                ct.ThrowIfCancellationRequested();
                await CommitAsync();
            }
            catch (Exception ex) when (ex is not ChangesKeptException)
            {
                await UndoAsync(ex);
                throw;
            }
        }

        // No token: a commit that was sent can't be taken back. Its time limit as for a copy.
        private async Task CommitAsync()
        {
            try
            {
                await ExecuteAsync("COMMIT", MySqlTableFill.CommitSeconds, CancellationToken.None);
            }
            // An error of the server's means that it didn't commit; everything else that nobody knows.
            catch (Exception ex) when (!MySqlTableEditor.IsRefusal(ex))
            {
                throw new ChangesKeptException(TableSetMessages.OutcomeUnknown, ex);
            }
        }

        // Throws ChangesKeptException when the server says that something stayed. A lost session is rolled back by the server.
        private async Task UndoAsync(Exception failure)
        {
            if (_connection.State != ConnectionState.Open)
            {
                return;
            }
            var notAllUndone = false;
            void Listen(object sender, MySqlInfoMessageEventArgs e) => notAllUndone |= e.Errors.Any(error => (int)error.ErrorCode == NotCompleteRollback);
            _connection.InfoMessage += Listen;
            var rollback = RollbackAsync();
            if (await Task.WhenAny(rollback, Task.Delay(MySqlTableFill.RollbackPatience)) != rollback)
            {
                _client.DisposeAfter(rollback);
                return;
            }
            _connection.InfoMessage -= Listen;
            await rollback;
            if (notAllUndone)
            {
                throw new ChangesKeptException("No rows were deleted, but a trigger also wrote to a table that can't roll back, and what it wrote there stays.", failure);
            }
        }

        private async Task RollbackAsync()
        {
            try
            {
                await ExecuteAsync("ROLLBACK", 0, CancellationToken.None);
            }
            catch (Exception)
            {
                // The connection is lost, and with it the transaction.
                await MySqlConnection.ClearPoolAsync(_connection);
            }
        }

        private async Task ExecuteAsync(string sql, int timeout, CancellationToken ct)
        {
            await using var command = new MySqlCommand(sql, _connection) { CommandTimeout = timeout };
            await command.ExecuteNonQueryAsync(ct);
        }

        private sealed class KeyRow
        {
            public string FromSchema { get; set; } = string.Empty;
            public string FromTable { get; set; } = string.Empty;
            public string ToSchema { get; set; } = string.Empty;
            public string ToTable { get; set; } = string.Empty;
        }
    }
}
