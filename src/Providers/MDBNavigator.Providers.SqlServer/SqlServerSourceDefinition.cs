using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.SqlServer
{
    // A source table as the catalog has it at one moment.
    internal sealed class SqlServerSourceDefinition
    {
        // One row, or none when there is no such table. Names are compared by the database's collation, as SQL Server itself does.
        // A disabled primary key keeps no duplicates out, so it doesn't count. predicate_type 0: a policy's filter, which hides rows;
        // a block predicate (1) only refuses writes.
        private const string TableSql = @"
SELECT s.name AS [Schema], t.name AS Name, CAST(CASE WHEN t.is_node = 1 OR t.is_edge = 1 THEN 1 ELSE 0 END AS bit) AS IsGraph, t.is_external AS IsExternal,
       t.is_memory_optimized AS IsMemoryOptimized, CAST(CASE WHEN t.temporal_type = 2 THEN 1 ELSE 0 END AS bit) AS HasHistory,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = t.object_id AND i.is_primary_key = 1 AND i.is_disabled = 1) THEN 1 ELSE 0 END AS bit) AS HasDisabledKey,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.security_predicates pr JOIN sys.security_policies pol ON pol.object_id = pr.object_id
                              WHERE pr.target_object_id = t.object_id AND pr.predicate_type = 0 AND pol.is_enabled = 1) THEN 1 ELSE 0 END AS bit) AS HasRowFilter,
       CAST(CASE WHEN d.snapshot_isolation_state = 1 THEN 1 ELSE 0 END AS bit) AS AllowsSnapshot, d.is_read_committed_snapshot_on AS ReadsCommittedSnapshot,
       ISNULL((SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0, 1)), 0) AS Rows
FROM sys.tables t
JOIN sys.schemas s ON s.schema_id = t.schema_id
JOIN sys.databases d ON d.database_id = DB_ID()
WHERE s.name = @schema AND t.name = @table;";

        // t: the column's type; b: the built-in type under an alias type (and under sysname), which a CLR type doesn't have. A built-in
        // type counts by its own name: SQL Server 2025 says varbinary is under vector. A login may not see a user's type (t is null).
        // key_ordinal is 0 for a column that an index only includes or is partitioned by.
        // q: a default that is exactly the next number of a sequence numbers the column as an identity does. In anything else, say
        // NEXT VALUE FOR [s].[n]*(2), what is behind the first words is no object's name. The login may not see the default (null).
        // QUOTENAME around the column too: without it the answer for a name with a dot or a bracket is no, or nothing (tried).
        // Without a graph table's own columns.
        private const string ColumnsSql = @"
SELECT c.name AS Name, COALESCE(t.name, b.name) AS TypeName, CASE WHEN t.is_user_defined = 0 AND t.name <> N'sysname' THEN t.name ELSE b.name END AS BaseTypeName,
       c.max_length AS MaxLength, c.precision AS Precision, c.scale AS Scale, CAST(COLLATIONPROPERTY(c.collation_name, 'CodePage') AS int) AS CodePage,
       c.is_nullable AS IsNullable, c.is_computed AS IsComputed, c.is_column_set AS IsColumnSet, CAST(CASE WHEN c.encryption_type IS NULL THEN 0 ELSE 1 END AS bit) AS IsEncrypted,
       c.is_masked AS IsMasked, " + SqlServerMasking.IsMaskedForLogin + @" AS IsMaskedForLogin,
       CAST(CASE WHEN HAS_PERMS_BY_NAME(QUOTENAME(s.name) + N'.' + QUOTENAME(o.name), N'OBJECT', N'SELECT', QUOTENAME(c.name), N'COLUMN') = 1 THEN 1 ELSE 0 END AS bit) AS CanRead,
       CAST(k.key_ordinal AS int) AS KeyPosition, c.is_identity AS IsIdentity, CONVERT(nvarchar(40), COALESCE(n.increment_value, q.increment)) AS Increment
FROM sys.tables o
JOIN sys.schemas s ON s.schema_id = o.schema_id
JOIN sys.columns c ON c.object_id = o.object_id AND c.graph_type IS NULL
LEFT JOIN sys.types t ON t.user_type_id = c.user_type_id
LEFT JOIN sys.types b ON b.user_type_id = c.system_type_id
LEFT JOIN sys.indexes i ON i.object_id = o.object_id AND i.is_primary_key = 1 AND i.is_disabled = 0
LEFT JOIN sys.index_columns k ON k.object_id = i.object_id AND k.index_id = i.index_id AND k.column_id = c.column_id AND k.key_ordinal > 0
LEFT JOIN sys.identity_columns n ON n.object_id = c.object_id AND n.column_id = c.column_id
LEFT JOIN sys.default_constraints f ON f.object_id = c.default_object_id
LEFT JOIN sys.sequences q ON q.object_id = OBJECT_ID(CASE WHEN f.definition LIKE N'(NEXT VALUE FOR %)' THEN SUBSTRING(f.definition, 17, LEN(f.definition) - 17) END)
WHERE s.name = @schema AND o.name = @table
ORDER BY c.column_id;";

        private readonly SqlServerSourceTableRow _table;
        private readonly IReadOnlyList<SqlServerSourceColumnRow> _columns;

        private SqlServerSourceDefinition(SqlServerSourceTableRow table, IReadOnlyList<SqlServerSourceColumnRow> columns)
        {
            _table = table;
            _columns = columns;
            Table = SqlServerSourceColumns.Table(table, columns, out var sources);
            Sources = sources;
        }

        public SharedTable Table { get; }
        // The catalog's row of each of Table.Columns.
        public IReadOnlyDictionary<SharedColumn, SqlServerSourceColumnRow> Sources { get; }
        public bool TakesSnapshot => _table.TakesSnapshot;
        public bool HasRowFilter => _table.HasRowFilter;
        public long CatalogRows => _table.Rows;

        // With the connection's time limit of 30 seconds, also in a copy: a server that went silent, or someone who keeps the table
        // locked to change it, mustn't hold a request for ever.
        internal static async Task<SqlServerSourceDefinition> ReadAsync(SqlServerSourceConnection connection, string schema, string table, CancellationToken ct)
        {
            var (row, columns) = await connection.QueryAsync(TableSql + ColumnsSql, [("@schema", schema), ("@table", table)], reader =>
            {
                var tables = reader.Parse<SqlServerSourceTableRow>().ToList();
                reader.NextResult();
                return (tables.SingleOrDefault(), reader.Parse<SqlServerSourceColumnRow>().ToList());
            }, ct);
            return row is null ? throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found.") : new SqlServerSourceDefinition(row, columns);
        }

        // Whether nothing changed but the number of rows.
        internal bool IsSame(SqlServerSourceDefinition other)
            => _table with { Rows = 0 } == other._table with { Rows = 0 } && _columns.SequenceEqual(other._columns);
    }
}
