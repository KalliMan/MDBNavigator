using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using Npgsql;

namespace MDBNavigator.Providers.PostgreSQL
{
    // The foreign keys of tables that a copy fills, and the deletion of their rows before a copy that replaces them.
    internal sealed class PostgresTableSetWriter : ITableSetWriter
    {
        // The severity of an error that ends the transaction, but not the connection (as in PostgresTableCopier).
        private const string PostgresErrorSeverity = "ERROR";

        // conparentid = 0: only keys that were declared where they stand, as in PostgresSchemaReader.GetDiagram.
        private const string KeysSql = @"
select fn.nspname as fromschema, fc.relname as fromtable, tn.nspname as toschema, tc.relname as totable
from pg_catalog.pg_constraint con
join pg_catalog.pg_class fc on fc.oid = con.conrelid
join pg_catalog.pg_namespace fn on fn.oid = fc.relnamespace
join pg_catalog.pg_class tc on tc.oid = con.confrelid
join pg_catalog.pg_namespace tn on tn.oid = tc.relnamespace
where con.contype = 'f' and con.conparentid = 0;";

        private const string PartitionsSql = @"
select cn.nspname as childschema, c.relname as childname, pn.nspname as parentschema, p.relname as parentname
from pg_catalog.pg_inherits i
join pg_catalog.pg_class c on c.oid = i.inhrelid
join pg_catalog.pg_namespace cn on cn.oid = c.relnamespace
join pg_catalog.pg_class p on p.oid = i.inhparent
join pg_catalog.pg_namespace pn on pn.oid = p.relnamespace
where c.relispartition;";

        private const string KindSql = @"
select c.relkind::text
from pg_catalog.pg_class c
join pg_catalog.pg_namespace n on n.oid = c.relnamespace
where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p');";

        private readonly NpgsqlConnection _connection;

        public PostgresTableSetWriter(NpgsqlConnection connection)
        {
            _connection = connection;
        }

        public async Task<TableSetKeys> ReadKeys(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            var keys = (await _connection.QueryAsync<KeyRow>(PostgresCommands.Command(KeysSql, ct: ct))).ToList();
            var parents = (await _connection.QueryAsync<PartitionRow>(PostgresCommands.Command(PartitionsSql, ct: ct)))
                .ToDictionary(r => (r.ChildSchema, r.ChildName), r => (r.ParentSchema, r.ParentName));
            var picked = tables.Select(table => (schema, table)).ToHashSet();

            // A partition is its partitioned table's part, so its key is that table's, unless the partition itself was picked.
            (string Schema, string Table) Lift((string Schema, string Table) end)
            {
                for (var depth = 0; depth < 100 && !picked.Contains(end) && parents.TryGetValue(end, out var parent); depth++)
                {
                    end = parent;
                }
                return end;
            }

            // A key that is declared on a partitioned table holds for its partitions too, and the catalog names only the table
            // (conparentid = 0). So for each picked partition: the tables above it, whose keys are its own as well.
            var above = new Dictionary<(string, string), List<(string Schema, string Table)>>();
            foreach (var partition in picked)
            {
                var current = partition;
                for (var depth = 0; depth < 100 && parents.TryGetValue(current, out var parent); depth++)
                {
                    current = parent;
                    if (!above.TryGetValue(current, out var below))
                    {
                        above[current] = below = [];
                    }
                    below.Add(partition);
                }
            }
            // Both: the end as its table's, and as each picked partition's below it. Without the second, emptying a partition could
            // delete, by ON DELETE CASCADE, the rows of a table that nobody picked.
            IEnumerable<(string Schema, string Table)> Ends((string Schema, string Table) end)
                => above.TryGetValue(end, out var below) ? below.Prepend(Lift(end)) : [Lift(end)];

            var found = keys.SelectMany(key => Ends((key.FromSchema, key.FromTable)).SelectMany(from => Ends((key.ToSchema, key.ToTable)).Select(to => (From: from, To: to))))
                .Where(key => picked.Contains(key.From) || picked.Contains(key.To))
                .Select(key => new TableSetKey(key.From.Schema, key.From.Table, key.To.Schema, key.To.Table))
                .Distinct()
                .ToList();
            // PostgreSQL's catalog keeps Film and film apart.
            return new TableSetKeys { IgnoreCase = false, Keys = found };
        }

        public async Task Empty(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            // Disposing it without a commit undoes everything.
            await using var transaction = await _connection.BeginTransactionAsync(ct);

            // All of them are looked up before the first row goes.
            var targets = new List<(string Table, string From)>();
            foreach (var table in tables)
            {
                var kind = await _connection.ExecuteScalarAsync<string?>(PostgresCommands.Command(KindSql, new { schema, table }, ct, transaction))
                    ?? throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found in {_connection.Database}.");
                var name = PostgresTableCopySql.QualifiedName(schema, table);
                // only: the rows of tables that inherit from this one aren't this table's. A partitioned table has no rows of its own,
                // so "only" would delete nothing there.
                targets.Add((table, kind == "p" ? name : "only " + name));
            }

            foreach (var (table, from) in targets)
            {
                await ExecuteAsync($"delete from {from}", transaction, ct);
                // A trigger can keep rows without an error.
                await using var check = new NpgsqlCommand($"select exists (select 1 from {from})", _connection, transaction) { CommandTimeout = 0 };
                if (await check.ExecuteScalarAsync(ct) is not false)
                {
                    throw new InvalidScriptException(TableSetMessages.RowsStayed(table));
                }
            }

            // The last moment to stop.
            ct.ThrowIfCancellationRequested();
            await CommitAsync(transaction);
        }

        // As PostgresTableCopier.CommitAsync: no time limit, because deferred constraint triggers can make a commit long, and no
        // token, because a commit that was sent can't be taken back.
        private async Task CommitAsync(NpgsqlTransaction transaction)
        {
            try
            {
                await using var commit = new NpgsqlCommand("commit", _connection, transaction) { CommandTimeout = 0 };
                await commit.ExecuteNonQueryAsync(CancellationToken.None);
            }
            // With severity ERROR the server has rolled everything back.
            catch (Exception ex) when (ex is not PostgresException { InvariantSeverity: PostgresErrorSeverity })
            {
                throw new ChangesKeptException(TableSetMessages.OutcomeUnknown, ex);
            }
        }

        private async Task ExecuteAsync(string sql, NpgsqlTransaction transaction, CancellationToken ct)
        {
            await using var command = new NpgsqlCommand(sql, _connection, transaction) { CommandTimeout = 0 };
            await command.ExecuteNonQueryAsync(ct);
        }

        private sealed class KeyRow
        {
            public string FromSchema { get; set; } = string.Empty;
            public string FromTable { get; set; } = string.Empty;
            public string ToSchema { get; set; } = string.Empty;
            public string ToTable { get; set; } = string.Empty;
        }

        private sealed class PartitionRow
        {
            public string ChildSchema { get; set; } = string.Empty;
            public string ChildName { get; set; } = string.Empty;
            public string ParentSchema { get; set; } = string.Empty;
            public string ParentName { get; set; } = string.Empty;
        }
    }
}
