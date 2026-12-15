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
        public async Task<IEnumerable<DbDatabase>> GetDatabases(CancellationToken ct = default)
            => await _connection.QueryAsync<DbDatabase>(SqlServerCommands.Command(@"
SELECT CAST(database_id AS nvarchar(11)) AS InternalId, name AS Name
FROM sys.databases
WHERE state = 0 AND HAS_DBACCESS(name) = 1 AND name <> N'model'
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

        // The ER diagram comes in 2.8h, the editor's names in 2.8g; until then refused as the other parts are.
        public Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Diagram);

        public Task<CompletionSchema> GetCompletionSchema(CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Autocomplete);

        // What the tree lists of some object types: the user's own objects, sorted by schema and name. Left out: the built-in
        // schemas (sys, INFORMATION_SCHEMA, guest, and the db_* role schemas, ids 16384-16393; by id, so a user's own
        // schema called db_something stays), the objects SQL Server ships itself (is_ms_shipped: msdb's hundreds of tables
        // and procedures, master's spt_ tables), and temporary tables (#name, ##name, which tempdb lists).
        // withProcedureType: the procedure and function lists carry DbProcedure.ProcedureType, sent as @ProcedureType.
        private static string ObjectsQuery(string types, bool withProcedureType = false) => $@"
SELECT s.name AS DatabaseSchema, o.name AS Name{(withProcedureType ? ", @ProcedureType AS ProcedureType" : "")}
FROM sys.objects o
JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE o.type IN ({types})
  AND o.is_ms_shipped = 0
  AND o.name NOT LIKE N'#%'
  AND s.name NOT IN (N'sys', N'INFORMATION_SCHEMA', N'guest')
  AND s.schema_id NOT BETWEEN 16384 AND 16393
ORDER BY s.name, o.name;";
    }
}
