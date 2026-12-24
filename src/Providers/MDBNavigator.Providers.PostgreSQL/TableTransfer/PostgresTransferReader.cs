using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using Npgsql;
using System.Data;

namespace MDBNavigator.Providers.PostgreSQL
{
    // PostgreSQL's reading half of a copy to another database type. The rows come as COPY text, as within one type
    // (PostgresTableCopier), but here they are parsed: every type's own output is close to its shared form, and a type without
    // one travels as that output, so the SQL needs no cast.
    internal sealed class PostgresTransferReader : ITableTransferReader
    {
        // On top of the copier's settings, so that a moment always comes with +00. Local: gone with the transaction.
        internal const string SessionSettingsSql = PostgresTableCopySql.SessionSettingsSql + " set local timezone = 'UTC';";

        // row_security_active: whether policies hide rows from this user. The owner and superusers see all.
        // can...: without USAGE on the schema nothing in it can be read, whatever the table grants.
        private const string TableSql = @"
select c.relkind::text as kind, c.reltuples::float8 as tuples,
       pg_catalog.row_security_active(c.oid) as hasrowsecurity,
       (pg_catalog.has_schema_privilege(n.oid, 'USAGE') and pg_catalog.has_table_privilege(c.oid, 'SELECT')) as canreadall,
       (pg_catalog.has_schema_privilege(n.oid, 'USAGE') and pg_catalog.has_any_column_privilege(c.oid, 'SELECT')) as canreadsome
from pg_catalog.pg_class c
join pg_catalog.pg_namespace n on n.oid = c.relnamespace
where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p');";

        // base: each column's type, then, while that is a domain, the type under it with the domain's modifier. The row whose
        // type is no domain is the last one. A domain's NOT NULL and checks can sit at any depth.
        // keyposition: the index of a primary key can also hold INCLUDE columns, after the indnkeyatts that are the key.
        // increment: the identity's sequence depends on the column; a default depends on the sequence it uses.
        private const string ColumnsSql = @"
with recursive base as (
    select a.attrelid, a.attnum, a.atttypid as typid, a.atttypmod as typmod, a.attnotnull as notnull, false as haschecks
    from pg_catalog.pg_class c
    join pg_catalog.pg_namespace n on n.oid = c.relnamespace
    join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
    where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p')
    union all
    select b.attrelid, b.attnum, t.typbasetype, t.typtypmod, b.notnull or t.typnotnull,
           b.haschecks or exists (select 1 from pg_catalog.pg_constraint k where k.contypid = t.oid and k.contype = 'c')
    from base b
    join pg_catalog.pg_type t on t.oid = b.typid and t.typtype = 'd'
)
select a.attname as name,
       pg_catalog.format_type(a.atttypid, a.atttypmod) as datatype,
       pg_catalog.format_type(b.typid, b.typmod) as basedatatype,
       b.typid::int8 as typeid, b.typmod as typemodifier, t.typtype::text as typekind,
       a.atttypid <> b.typid as isdomain, b.haschecks as hasdomainchecks, b.notnull as notnull,
       a.attidentity <> '' as isidentity,
       case when a.attgenerated = '' then pg_catalog.pg_get_expr(d.adbin, d.adrelid) end as defaultexpression,
       (select min(s.seqincrement)
        from pg_catalog.pg_depend p
        join pg_catalog.pg_sequence s on s.seqrelid = case when a.attidentity <> '' then p.objid else p.refobjid end
        where p.refclassid = 'pg_catalog.pg_class'::regclass
          and case when a.attidentity <> ''
                   then p.classid = 'pg_catalog.pg_class'::regclass and p.refobjid = a.attrelid and p.refobjsubid = a.attnum and p.deptype = 'i'
                   else p.classid = 'pg_catalog.pg_attrdef'::regclass and p.objid = d.oid end) as increment,
       (pg_catalog.has_schema_privilege(c.relnamespace, 'USAGE') and pg_catalog.has_column_privilege(c.oid, a.attnum, 'SELECT')) as canread,
       (select k.n::int from pg_catalog.pg_index i, unnest(i.indkey) with ordinality as k(attnum, n)
         where i.indrelid = a.attrelid and i.indisprimary and k.n <= i.indnkeyatts and k.attnum = a.attnum) as keyposition
from base b
join pg_catalog.pg_type t on t.oid = b.typid and t.typtype <> 'd'
join pg_catalog.pg_attribute a on a.attrelid = b.attrelid and a.attnum = b.attnum
join pg_catalog.pg_class c on c.oid = a.attrelid
left join pg_catalog.pg_attrdef d on d.adrelid = a.attrelid and d.adnum = a.attnum
order by a.attnum;";

        private readonly NpgsqlConnection _connection;

        public PostgresTransferReader(NpgsqlConnection connection)
        {
            _connection = connection;
        }

        public async Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default)
        {
            // In a transaction, so that its two queries see the same catalog.
            await using var transaction = await BeginAsync(ct);
            return (await ReadTableAsync(schema, table, transaction, ct)).Table;
        }

        public async Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default)
        {
            // Outside the transaction: a query inside would take the snapshot, and that must come after the lock.
            var access = await FindAsync(schema, table, null, ct);
            var transaction = await BeginAsync(ct);
            try
            {
                await LockAsync(schema, table, access, transaction, ct);
                var (described, charColumns) = await ReadTableAsync(schema, table, transaction, ct);
                return new PostgresTransferSource(_connection, transaction, described, charColumns);
            }
            catch
            {
                await EndAsync(transaction);
                throw;
            }
        }

        // One read-only snapshot, which begins with the first query.
        private async Task<NpgsqlTransaction> BeginAsync(CancellationToken ct)
        {
            var transaction = await _connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            try
            {
                await ExecuteAsync("set transaction read only; " + SessionSettingsSql, transaction, ct);
                return transaction;
            }
            catch
            {
                await EndAsync(transaction);
                throw;
            }
        }

        // Keeps the table as it is described until the rows are read: nobody can drop it or change a column's type meanwhile.
        // Before the snapshot, because TRUNCATE and an ALTER that rewrites the table aren't versioned: to a snapshot older than
        // they are the table is empty, without an error. Others can read and write the table as before.
        private async Task LockAsync(string schema, string table, TableRow access, NpgsqlTransaction transaction, CancellationToken ct)
        {
            var name = PostgresTableCopySql.QualifiedName(schema, table);
            // LOCK TABLE needs the right to read the whole table. For who may read some columns, a query of no rows locks it too, but
            // it takes the snapshot first. So it doesn't wait: a change that was waited for would be the empty table above.
            // limit 0, not where false: a condition that is never true leaves the partitions of a partitioned table out, unlocked.
            var sql = access.CanReadAll ? $"lock table {name} in access share mode"
                : access.CanReadSome ? $"set local lock_timeout = '1ms'; select from {name} limit 0; set local lock_timeout to default"
                : null;
            if (sql is null)
            {
                return;
            }
            try
            {
                // No time limit: it waits for who changes the table, and the user has Stop.
                await ExecuteAsync(sql, transaction, ct, timeout: 0);
            }
            catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName)
            {
                // Dropped since FindAsync.
                throw NotFound(schema, table);
            }
            // Also when the login has a lock_timeout of its own.
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
            {
                throw new InvalidScriptException($"Table {schema}.{table} is being changed right now. Try again when that is done.", ex);
            }
        }

        private async Task<TableRow> FindAsync(string schema, string table, NpgsqlTransaction? transaction, CancellationToken ct)
            => await _connection.QueryFirstOrDefaultAsync<TableRow>(Command(TableSql, new { schema, table }, transaction, ct))
                ?? throw NotFound(schema, table);

        // charColumns: the names of the char(n) columns, which SharedColumn doesn't tell apart.
        private async Task<(SharedTable Table, IReadOnlySet<string> CharColumns)> ReadTableAsync(string schema, string table, NpgsqlTransaction transaction, CancellationToken ct)
        {
            var info = await FindAsync(schema, table, transaction, ct);
            var rows = (await _connection.QueryAsync<PostgresTransferColumnRow>(Command(ColumnsSql, new { schema, table }, transaction, ct))).AsList();

            var remarks = new List<TransferRemark>();
            if (info.HasRowSecurity)
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Loss, "Row-level security is on for this table, so only the rows that you may see are copied."));
            }
            // Besides the reason at each column: this one is the copy's error. A table without columns is TransferReview.Of's.
            if (rows.Count > 0 && !rows.Any(row => row.CanRead))
            {
                remarks.Add(new TransferRemark(TransferRemarkWeight.Blocks, "You aren't allowed to read this table."));
            }
            var described = new SharedTable
            {
                Schema = schema,
                Name = table,
                Columns = rows.Where(row => row.CanRead).Select(PostgresTransferColumns.Column).ToList(),
                LeftOut = rows.Where(row => !row.CanRead).Select(PostgresTransferColumns.LeftOut).ToList(),
                // As PostgresTableCopier: a partitioned table's own number means nothing.
                EstimatedRows = info.Kind == "r" && info.Tuples > 0 ? (long)info.Tuples : null,
                Remarks = remarks
            };
            return (described, rows.Where(row => row.TypeId == PostgresTransferColumns.Bpchar).Select(row => row.Name).ToHashSet(StringComparer.Ordinal));
        }

        // timeout in seconds; null: the connection's own. With none, the first command of a transaction never ended when the server had
        // gone silent, not even when ct was cancelled.
        private async Task ExecuteAsync(string sql, NpgsqlTransaction transaction, CancellationToken ct, int? timeout = null)
        {
            await using var command = new NpgsqlCommand(sql, _connection, transaction);
            if (timeout is { } seconds)
            {
                command.CommandTimeout = seconds;
            }
            await command.ExecuteNonQueryAsync(ct);
        }

        private static CommandDefinition Command(string sql, object parameters, NpgsqlTransaction? transaction, CancellationToken ct)
            => new(sql, parameters, transaction, cancellationToken: ct);

        // Nothing to save. A connection that broke has ended its transaction itself, and that mustn't hide the first error.
        internal static async Task EndAsync(NpgsqlTransaction transaction)
        {
            try
            {
                await transaction.DisposeAsync();
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or IOException)
            {
            }
        }

        private static DatabaseObjectNotFoundException NotFound(string schema, string table) => new($"Table {schema}.{table} was not found.");

        private sealed class TableRow
        {
            public string Kind { get; set; } = string.Empty;
            public double Tuples { get; set; }
            public bool HasRowSecurity { get; set; }
            public bool CanReadAll { get; set; }
            public bool CanReadSome { get; set; }
        }
    }
}
