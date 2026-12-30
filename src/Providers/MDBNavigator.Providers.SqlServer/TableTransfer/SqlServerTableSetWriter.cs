using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using Microsoft.Data.SqlClient;

namespace MDBNavigator.Providers.SqlServer
{
    // The foreign keys of tables that a copy fills, and the deletion of their rows before a copy that replaces them.
    internal sealed class SqlServerTableSetWriter : ITableSetWriter
    {
        // Whether the database's names ignore case (as the completion's CaseSensitive), then the keys that are enforced.
        private const string KeysSql = @"
SELECT CAST(CASE WHEN N'a' = N'A' COLLATE CATALOG_DEFAULT THEN 1 ELSE 0 END AS bit);

SELECT fs.name AS FromSchema, ft.name AS FromTable, ts.name AS ToSchema, tt.name AS ToTable
FROM sys.foreign_keys f
JOIN sys.tables ft ON ft.object_id = f.parent_object_id
JOIN sys.schemas fs ON fs.schema_id = ft.schema_id
JOIN sys.tables tt ON tt.object_id = f.referenced_object_id
JOIN sys.schemas ts ON ts.schema_id = tt.schema_id
WHERE f.is_disabled = 0;";

        private const string ExistsSql = @"
SELECT COUNT(*) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = @schema AND t.name = @table;";

        private readonly SqlConnection _connection;

        public SqlServerTableSetWriter(SqlConnection connection)
        {
            _connection = connection;
        }

        public async Task<TableSetKeys> ReadKeys(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            using var multi = await _connection.QueryMultipleAsync(SqlServerCommands.Command(KeysSql, ct: ct));
            var ignoreCase = await multi.ReadSingleAsync<bool>();
            var keys = (await multi.ReadAsync<KeyRow>()).ToList();

            var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var picked = tables.ToHashSet(comparer);
            bool IsPicked(string keySchema, string table) => comparer.Equals(keySchema, schema) && picked.Contains(table);
            return new TableSetKeys
            {
                IgnoreCase = ignoreCase,
                Keys = keys.Where(key => IsPicked(key.FromSchema, key.FromTable) || IsPicked(key.ToSchema, key.ToTable))
                    .Select(key => new TableSetKey(key.FromSchema, key.FromTable, key.ToSchema, key.ToTable))
                    .Distinct()
                    .ToList()
            };
        }

        public async Task Empty(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            // All of them are looked up before the first row goes.
            foreach (var table in tables)
            {
                if (await _connection.ExecuteScalarAsync<int>(SqlServerCommands.Command(ExistsSql, new { schema, table }, ct)) == 0)
                {
                    throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found in {_connection.Database}.");
                }
            }

            // The marker of an earlier deletion through this connection would be in the way, and its row would count as a commit.
            await _connection.ExecuteAsync(SqlServerCommands.Command("DROP TABLE IF EXISTS #mdbnavigator_changes;", ct: ct));

            // No time limit for the commit and the rollback: they take as long as the rows need.
            var transaction = new SqlServerGuardedTransaction(_connection, endTimeoutSeconds: 0);
            var isSaving = false;
            try
            {
                await transaction.BeginAsync(ct);
                foreach (var table in tables)
                {
                    var name = SqlServerIdentifier.Qualified(schema, table);
                    if (!(await transaction.RunAsync($"DELETE FROM {name};", [], 0, ct)).Intact)
                    {
                        throw new InvalidScriptException($"A trigger of {table} rolled the deletion back.");
                    }
                    // A trigger can keep rows without an error.
                    await using var check = new SqlCommand($"SELECT CASE WHEN EXISTS (SELECT 1 FROM {name}) THEN 1 ELSE 0 END;", _connection) { CommandTimeout = 0 };
                    if (await check.ExecuteScalarAsync(ct) is not 0)
                    {
                        throw new InvalidScriptException(TableSetMessages.RowsStayed(table));
                    }
                }
                // The last moment to stop.
                ct.ThrowIfCancellationRequested();
                isSaving = true;
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                // As SqlServerStagedRows.WriteAsync: a server that doesn't answer has rolled back or will, unless the commit was on
                // its way, or a trigger committed.
                if (await transaction.UndoAsync() && (isSaving || transaction.WasCommitted))
                {
                    throw new ChangesKeptException(isSaving ? TableSetMessages.OutcomeUnknown
                        : "A trigger may have saved the deletion before it was checked, so it isn't known whether the old rows are gone. Look at the tables before you go on.", ex);
                }
                throw;
            }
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
