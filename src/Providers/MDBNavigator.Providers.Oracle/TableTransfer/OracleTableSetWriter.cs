using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using Oracle.ManagedDataAccess.Client;

namespace MDBNavigator.Providers.Oracle
{
    // The foreign keys of tables that a copy fills, and the deletion of their rows before a copy that replaces them.
    internal sealed class OracleTableSetWriter : ITableSetWriter
    {
        // Every key that begins or ends at a table of the schema. In two halves: joined with OR the server takes seconds.
        private const string KeysQuery = @"
SELECT c.owner, c.table_name, r.owner, r.table_name
FROM sys.all_constraints c
JOIN sys.all_constraints r ON r.owner = c.r_owner AND r.constraint_name = c.r_constraint_name
WHERE c.constraint_type = 'R' AND c.owner = :owner_name
UNION
SELECT c.owner, c.table_name, r.owner, r.table_name
FROM sys.all_constraints r
JOIN sys.all_constraints c ON c.r_owner = r.owner AND c.r_constraint_name = r.constraint_name
WHERE c.constraint_type = 'R' AND r.owner = :owner_name AND r.constraint_type IN ('P', 'U')";

        private readonly OracleClient _client;

        internal OracleTableSetWriter(OracleClient client) => _client = client;

        public async Task<TableSetKeys> ReadKeys(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            await using var command = new OracleCommand(KeysQuery, _client.Connection) { BindByName = true, CommandTimeout = OracleCommands.TimeoutSeconds };
            command.Parameters.Add(OracleCopyCatalog.Name("owner_name", schema));
            await using var reader = await command.ExecuteReaderAsync(ct);
            var picked = tables.ToHashSet(StringComparer.Ordinal);
            var keys = new List<TableSetKey>();
            while (await reader.ReadAsync(ct))
            {
                var key = new TableSetKey(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
                if ((key.FromSchema == schema && picked.Contains(key.FromTable)) || (key.ToSchema == schema && picked.Contains(key.ToTable)))
                {
                    keys.Add(key);
                }
            }
            return new TableSetKeys { IgnoreCase = false, Keys = keys };
        }

        // With DELETE and never TRUNCATE, which saves by itself and can't be undone. Oracle checks a key that points to its own table only at the end of the
        // statement, so the rows need no order.
        // Unlike a copy (OracleTableFill.UndoAsync) it doesn't ask whether the connection was closed: what is saved then are rows of an array that the driver's Cancel
        // hit in the middle, and a DELETE is one statement. Stopped at many moments it never saved a part, and a closed connection saved nothing (tried).
        public async Task Empty(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            _client.CheckSchema(schema);
            var transaction = new OracleGuardedTransaction(_client.Connection, _client.Connections, _client.Session);
            try
            {
                // All of them are looked at and locked before the first row goes.
                var written = new List<(string Name, string Sql)>();
                foreach (var name in tables)
                {
                    OracleIdentifier.WriteInput(name, nameof(tables));
                    var table = await OracleCopyCatalog.ReadTargetAsync(transaction, _client.Session, schema, name, ct);
                    if (table.WriteProblem is { } problem)
                    {
                        throw new InvalidScriptException($"{name} {problem}, so its rows can't be deleted. Nothing was deleted.");
                    }
                    await OracleTableFill.LockAsync(transaction, table.WithSchema, name, ct);
                    written.Add((name, table.WithSchema));
                }
                foreach (var (name, table) in written)
                {
                    await transaction.ChangeAsync($"DELETE FROM {table}", [], 0, ct);
                    // A trigger can add rows again.
                    if (await transaction.QueryAsync(transaction.Command($"SELECT COUNT(*) FROM {table} WHERE ROWNUM = 1", []), (_, reader) => reader.Read() && reader.GetInt32(0) > 0, 0, ct))
                    {
                        throw new InvalidScriptException(TableSetMessages.RowsStayed(name));
                    }
                }
                // The last moment to stop.
                ct.ThrowIfCancellationRequested();
                await transaction.CommitAsync(TimeSpan.FromMinutes(5));
            }
            catch (OracleGuardedTransaction.NotConfirmedException ex)
            {
                throw new ChangesKeptException(TableSetMessages.OutcomeUnknown, ex);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidScriptException("The target server didn't answer in time. Nothing was deleted.", ex);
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
    }
}
