using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using Microsoft.Data.SqlClient;

namespace MDBNavigator.Providers.SqlServer
{
    internal sealed class SqlServerSchemaReader : ISchemaReader
    {
        private readonly SqlConnection _connection;

        public SqlServerSchemaReader(SqlConnection connection)
        {
            _connection = connection;
        }

        // Only the databases this login can open (HAS_DBACCESS): opening any other one fails, and a tree node that can only
        // show an error is no use. Only online ones (state 0), for the same reason. model is the template for new databases,
        // left out as PostgreSQL's templates are; master, msdb and tempdb stay. Newest first, as for PostgreSQL.
        // A contained database's own user (a user with a password, without a login) can open that database only, but
        // HAS_DBACCESS says 1 for master and tempdb too: it may USE them, not connect to them, which is what the app does.
        // authenticating_database_id tells the two apart: 1 (master) for a login. Everyone sees their own session.
        public async Task<IEnumerable<DbDatabase>> GetDatabases(CancellationToken ct = default)
            => await _connection.QueryAsync<DbDatabase>(SqlServerCommands.Command(@"
SELECT CAST(database_id AS nvarchar(11)) AS InternalId, name AS Name
FROM sys.databases
WHERE state = 0 AND HAS_DBACCESS(name) = 1 AND name <> N'model'
    AND (name = DB_NAME() OR (SELECT authenticating_database_id FROM sys.dm_exec_sessions WHERE session_id = @@SPID) = 1)
ORDER BY database_id DESC;", ct: ct));

        public async Task<IEnumerable<DbTable>> GetTables(CancellationToken ct = default)
            => await _connection.QueryAsync<DbTable>(SqlServerCommands.Command(ObjectsQuery("'U'"), ct: ct));

        public async Task<IEnumerable<DbView>> GetViews(CancellationToken ct = default)
            => await _connection.QueryAsync<DbView>(SqlServerCommands.Command(ObjectsQuery("'V'"), ct: ct));

        // T-SQL procedures (P) and CLR ones (PC).
        public async Task<IEnumerable<DbProcedure>> GetStoredProcedures(CancellationToken ct = default)
            => await _connection.QueryAsync<DbProcedure>(SqlServerCommands.Command(
                ObjectsQuery("'P', 'PC'", withProcedureType: true), new { ProcedureType = (int)ProcedureType.Procedure }, ct));

        // Scalar (FN), inline table-valued (IF) and multi-statement (TF) functions, and CLR ones (FS scalar, FT table-valued).
        public async Task<IEnumerable<DbProcedure>> GetFunctions(CancellationToken ct = default)
            => await _connection.QueryAsync<DbProcedure>(SqlServerCommands.Command(
                ObjectsQuery("'FN', 'IF', 'TF', 'FS', 'FT'", withProcedureType: true), new { ProcedureType = (int)ProcedureType.Function }, ct));

        // Names are compared with the database's collation (usually case-insensitive), as SQL Server itself resolves them.
        // A name that isn't a table gives three empty lists, as for PostgreSQL.
        public async Task<TableDefinition> GetTableDefinition(string schema, string table, CancellationToken ct = default)
        {
            // MaxLength: characters for the character types (sys.columns counts bytes, two per nchar/nvarchar character),
            // bytes for binary and varbinary, -1 for max (the UI shows "max"), null for other types and alias types.
            // DataType: an alias type keeps its own name; decimal/numeric carry precision and scale, time/datetime2/
            // datetimeoffset their scale, as SSMS shows them.
            // The catalog hides a user-defined type (v) from a login without a permission on it. Its column is listed all the
            // same, with its base type (t), as the table's create script writes it. A hidden CLR type has no base type.
            const string query = @"
SELECT c.name AS ColumnName,
       CASE WHEN t.is_user_defined = 0 AND t.name IN (N'decimal', N'numeric')
                THEN CONCAT(t.name, N'(', c.precision, N',', c.scale, N')')
            WHEN t.is_user_defined = 0 AND t.name IN (N'time', N'datetime2', N'datetimeoffset')
                THEN CONCAT(t.name, N'(', c.scale, N')')
            ELSE ISNULL(t.name, N'unknown type')
       END AS DataType,
       CASE WHEN t.is_user_defined = 1 THEN NULL
            WHEN t.name IN (N'char', N'varchar', N'binary', N'varbinary') THEN CAST(c.max_length AS int)
            WHEN t.name IN (N'nchar', N'nvarchar') THEN CASE WHEN c.max_length = -1 THEN -1 ELSE c.max_length / 2 END
       END AS MaxLength,
       c.is_nullable AS IsNullable
FROM sys.columns c
LEFT JOIN sys.types v ON v.user_type_id = c.user_type_id
LEFT JOIN sys.types t ON t.user_type_id = ISNULL(v.user_type_id, c.system_type_id)
JOIN sys.tables tb ON tb.object_id = c.object_id
JOIN sys.schemas s ON s.schema_id = tb.schema_id
WHERE s.name = @Schema AND tb.name = @Table
ORDER BY c.column_id;

SELECT i.name AS IndexName, i.is_unique AS IsUnique,
       CASE WHEN i.is_primary_key = 1 THEN 2
            WHEN i.is_unique_constraint = 1 THEN 3
            WHEN i.is_unique = 1 THEN 1
            ELSE 0
       END AS IndexType
FROM sys.indexes i
JOIN sys.tables tb ON tb.object_id = i.object_id
JOIN sys.schemas s ON s.schema_id = tb.schema_id
WHERE s.name = @Schema AND tb.name = @Table AND i.type > 0 AND i.is_hypothetical = 0
ORDER BY i.index_id;

SELECT o.name AS ConstraintName,
       CASE o.type WHEN 'PK' THEN 'PRIMARY KEY' WHEN 'UQ' THEN 'UNIQUE' WHEN 'F' THEN 'FOREIGN KEY'
                   WHEN 'C' THEN 'CHECK' WHEN 'D' THEN 'DEFAULT' END AS ConstraintType
FROM sys.objects o
JOIN sys.tables tb ON tb.object_id = o.parent_object_id
JOIN sys.schemas s ON s.schema_id = tb.schema_id
WHERE s.name = @Schema AND tb.name = @Table AND o.type IN ('PK', 'UQ', 'F', 'C', 'D')
ORDER BY CASE o.type WHEN 'PK' THEN 0 WHEN 'UQ' THEN 1 WHEN 'F' THEN 2 WHEN 'C' THEN 3 ELSE 4 END, o.name;";

            using var multi = await _connection.QueryMultipleAsync(SqlServerCommands.Command(query, new { Schema = schema, Table = table }, ct));
            return new TableDefinition
            {
                Columns = await multi.ReadAsync<TableColumn>(),
                Indexes = await multi.ReadAsync<TableIndex>(),
                Constraints = await multi.ReadAsync<TableConstraint>()
            };
        }

        // The tree's tables and the foreign keys between them; views have no keys. What the catalog hides from the login is
        // missing here too: a key to a table it may not see has no row in the second query. A disabled key stays: it still
        // says how the tables belong together. SqlServerDiagram keeps the limits and relies on this order: whole tables
        // by schema and name, the columns of a table together, and the temporal history tables last, so the limits cut them
        // first. SQL Server names an unnamed history table MSSQL_TemporalHistoryFor_<id>, which sorts among the real tables:
        // by name alone, 110 temporal tables would take 110 of the 200 boxes with their history, and 90 real tables the rest.
        // (temporal_type 1 is the history table; ledger_type would do the same job but is new in SQL Server 2022.)
        public async Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default)
        {
            var query = $@"
SELECT TOP (@Rows) s.name AS [Schema], o.name AS [Table], c.name AS ColumnName, {TypeColumns},
       ISNULL(c.is_nullable, 0) AS IsNullable,
       CAST(CASE WHEN pkc.column_id IS NULL THEN 0 ELSE 1 END AS bit) AS IsPrimaryKey
FROM sys.objects o
JOIN sys.tables tb ON tb.object_id = o.object_id
JOIN sys.schemas s ON s.schema_id = o.schema_id
{ColumnsWithTypes}
LEFT JOIN sys.indexes pk ON pk.object_id = o.object_id AND pk.is_primary_key = 1
LEFT JOIN sys.index_columns pkc ON pkc.object_id = pk.object_id AND pkc.index_id = pk.index_id AND pkc.column_id = c.column_id
WHERE o.type = 'U' AND {UserObjects}
ORDER BY CASE WHEN tb.temporal_type = 1 THEN 1 ELSE 0 END, s.name, o.name, c.column_id;

SELECT f.object_id AS Id, f.name AS Name,
       fs.name AS FromSchema, ft.name AS FromTable, fc.name AS FromColumn,
       ts.name AS ToSchema, tt.name AS ToTable, tc.name AS ToColumn
FROM sys.foreign_keys f
JOIN sys.tables ft ON ft.object_id = f.parent_object_id
JOIN sys.schemas fs ON fs.schema_id = ft.schema_id
JOIN sys.tables tt ON tt.object_id = f.referenced_object_id
JOIN sys.schemas ts ON ts.schema_id = tt.schema_id
JOIN sys.foreign_key_columns k ON k.constraint_object_id = f.object_id
JOIN sys.columns fc ON fc.object_id = k.parent_object_id AND fc.column_id = k.parent_column_id
JOIN sys.columns tc ON tc.object_id = k.referenced_object_id AND tc.column_id = k.referenced_column_id
ORDER BY fs.name, ft.name, f.name, k.constraint_column_id;";

            using var multi = await _connection.QueryMultipleAsync(SqlServerCommands.Command(query, new { Rows = SqlServerDiagram.MaxColumnRows + 1 }, ct));
            var columnRows = (await multi.ReadAsync<SqlServerDiagramColumnRow>()).ToList();
            return SqlServerDiagram.Build(columnRows, await multi.ReadAsync<SqlServerDiagramKeyRow>());
        }

        // The caps of PostgreSQL's completion (PostgresSchemaReader).
        private const int MaxCompletionColumns = 50_000;
        private const int MaxCompletionFunctions = 5_000;

        // The search path's schemas (s) before the others, so a cap cuts the names people need least. SCHEMA_NAME() is null
        // when the login's default schema doesn't exist; then only dbo is first.
        private const string SearchPathFirst = "CASE s.name WHEN SCHEMA_NAME() THEN 0 WHEN N'dbo' THEN 1 ELSE 2 END";

        // The same objects as the tree lists. What the catalog hides from the login (no permission on it) is missing here too.
        public async Task<CompletionSchema> GetCompletionSchema(CancellationToken ct = default)
        {
            // SCHEMA_NAME(): the login's default schema in this database, where SQL Server looks a name up before dbo.
            // One row per column; a relation without columns still gives one row (null column), so it is listed.
            // CATALOG_DEFAULT: the collation names are compared in, the database's own unless it is a contained one.
            var query = $@"
SELECT SCHEMA_NAME();

SELECT CAST(CASE WHEN N'a' = N'A' COLLATE CATALOG_DEFAULT THEN 0 ELSE 1 END AS bit);

SELECT s.name
FROM sys.schemas s
WHERE {UserSchemas}
ORDER BY s.name;

SELECT TOP (@Columns) s.name AS [Schema], o.name AS Name, CASE o.type WHEN 'V' THEN 'view' ELSE 'table' END AS Kind,
       c.name AS ColumnName, {TypeColumns}
FROM sys.objects o
JOIN sys.schemas s ON s.schema_id = o.schema_id
{ColumnsWithTypes}
WHERE o.type IN ('U', 'V') AND {UserObjects}
ORDER BY {SearchPathFirst}, s.name, o.name, c.column_id;

SELECT TOP (@Functions) s.name AS [Schema], o.name AS Name, CASE WHEN o.type IN ('P', 'PC') THEN 'procedure' WHEN o.type = 'SN' THEN 'synonym' ELSE 'function' END AS Kind
FROM sys.objects o
JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE o.type IN ('P', 'PC', 'FN', 'IF', 'TF', 'FS', 'FT', 'SN') AND {UserObjects}
ORDER BY {SearchPathFirst}, s.name, o.name;";

            using var multi = await _connection.QueryMultipleAsync(SqlServerCommands.Command(
                query, new { Columns = MaxCompletionColumns + 1, Functions = MaxCompletionFunctions + 1 }, ct));
            var defaultSchema = await multi.ReadSingleAsync<string?>();
            var caseSensitive = await multi.ReadSingleAsync<bool>();
            var schemas = (await multi.ReadAsync<string>()).ToList();
            var rows = (await multi.ReadAsync<CompletionRow>()).ToList();
            var functions = (await multi.ReadAsync<CompletionFunction>()).ToList();

            return new CompletionSchema
            {
                // Compared exactly: in a case-sensitive database, DBO and dbo are two schemas.
                SearchPath = new[] { defaultSchema, "dbo" }.OfType<string>().Distinct().ToList(),
                Schemas = schemas,
                Relations = rows.Take(MaxCompletionColumns)
                    .GroupBy(row => (row.Schema, row.Name, row.Kind))
                    .Select(relation => new CompletionRelation
                    {
                        Schema = relation.Key.Schema,
                        Name = relation.Key.Name,
                        Kind = relation.Key.Kind,
                        Columns = relation.Where(row => row.ColumnName is not null)
                            .Select(row => new CompletionColumn { Name = row.ColumnName!, DataType = row.TypeText })
                            .ToList()
                    })
                    .ToList(),
                Functions = functions.Take(MaxCompletionFunctions).ToList(),
                CaseSensitive = caseSensitive,
                Truncated = rows.Count > MaxCompletionColumns || functions.Count > MaxCompletionFunctions
            };
        }

        private sealed class CompletionRow : SqlServerTypedColumn
        {
            public string Schema { get; init; } = "";
            public string Name { get; init; } = "";
            public string Kind { get; init; } = "";
            public string? ColumnName { get; init; }
        }

        // Views too: one can have indexes. A columnstore index (5, 6) has all its columns marked as included, although they are what it is
        // made of. On a partitioned table SQL Server adds the partition column to an index that doesn't name it. It isn't a key then
        // (key_ordinal 0) and would come first, so the index would look as if it began with it. The other types than clustered (1) and
        // nonclustered (2) have key_ordinal 0 for their own columns too.
        public async Task<IReadOnlyList<IndexKey>> GetIndexKeys(IReadOnlyList<string> tables, CancellationToken ct = default)
            => tables.Count == 0 ? [] : (await _connection.QueryAsync<IndexKey>(SqlServerCommands.Command(@"
SELECT s.name AS [Schema], t.name AS [Table], i.name AS Name,
       CASE WHEN i.is_primary_key = 1 THEN 'primary key' WHEN i.is_unique = 1 THEN 'unique index' ELSE 'index' END AS Kind,
       CASE WHEN i.type = 2 THEN NULL ELSE LOWER(i.type_desc) END AS Method,
       c.name + CASE WHEN ic.is_descending_key = 1 THEN ' DESC' ELSE '' END AS [Key],
       CAST(CASE WHEN ic.is_included_column = 1 AND i.type NOT IN (5, 6) THEN 1 ELSE 0 END AS bit) AS IsIncluded,
       i.filter_definition AS Condition
FROM sys.indexes i
JOIN sys.objects t ON t.object_id = i.object_id AND t.type IN ('U', 'V')
JOIN sys.schemas s ON s.schema_id = t.schema_id
JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE t.name IN @Tables AND i.type > 0 AND i.is_hypothetical = 0 AND i.is_disabled = 0
  AND NOT (i.type IN (1, 2) AND ic.key_ordinal = 0 AND ic.is_included_column = 0)
ORDER BY s.name, t.name, i.is_primary_key DESC, i.name, ic.is_included_column, ic.key_ordinal, ic.index_column_id;",
                new { Tables = tables }, ct))).ToList();

        // The columns (c) of each object (o) with their types, for the completion and the diagram. An object without columns
        // keeps its row. A graph table's own columns ($node_id_1A2B... and hidden ones) are left out: nobody writes those
        // names. A type the login may not see (t) gives its base type (b), as in GetTableDefinition.
        private const string ColumnsWithTypes = @"LEFT JOIN sys.columns c ON c.object_id = o.object_id AND c.graph_type IS NULL
LEFT JOIN sys.types t ON t.user_type_id = c.user_type_id
LEFT JOIN sys.types b ON b.user_type_id = c.system_type_id AND t.name IS NULL";

        // What SqlServerTypedColumn reads of them.
        private const string TypeColumns = @"COALESCE(t.name, b.name) AS TypeName, ISNULL(t.is_user_defined, 0) AS IsUserDefinedType,
       ISNULL(c.max_length, 0) AS MaxLength, ISNULL(c.precision, 0) AS Precision, ISNULL(c.scale, 0) AS Scale";

        // The schemas (s) that aren't built in: without sys, INFORMATION_SCHEMA, guest, and the db_* role schemas, ids
        // 16384-16393; by id, so a user's own schema called db_something stays.
        private const string UserSchemas = "s.name NOT IN (N'sys', N'INFORMATION_SCHEMA', N'guest') AND s.schema_id NOT BETWEEN 16384 AND 16393";

        // The user's own objects (o) in those schemas (s). Left out: the objects SQL Server ships itself (is_ms_shipped: msdb's
        // hundreds of tables and procedures, master's spt_ tables), and temporary tables (#name, ##name, which tempdb lists).
        internal const string UserObjects = "o.is_ms_shipped = 0 AND o.name NOT LIKE N'#%' AND " + UserSchemas;

        // What the tree lists of some object types, sorted by schema and name.
        // withProcedureType: the procedure and function lists carry DbProcedure.ProcedureType, sent as @ProcedureType.
        private static string ObjectsQuery(string types, bool withProcedureType = false) => $@"
SELECT s.name AS DatabaseSchema, o.name AS Name{(withProcedureType ? ", @ProcedureType AS ProcedureType" : "")}
FROM sys.objects o
JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE o.type IN ({types}) AND {UserObjects}
ORDER BY s.name, o.name;";
    }
}
