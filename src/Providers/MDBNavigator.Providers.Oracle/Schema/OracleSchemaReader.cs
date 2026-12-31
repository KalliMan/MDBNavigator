using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using Oracle.ManagedDataAccess.Client;

namespace MDBNavigator.Providers.Oracle
{
    // A schema is what the app calls a database (spec, decision 7), so every object's DatabaseSchema is the open schema. Everything
    // comes from the ALL_ views, which show each user what they may see; never from DBA_.
    internal sealed class OracleSchemaReader : ISchemaReader
    {
        private readonly OracleConnection _connection;
        private readonly string _schema;

        internal OracleSchemaReader(OracleConnection connection, string schema)
        {
            _connection = connection;
            _schema = schema;
        }

        // The user's own schema first, also without objects, then the others that have an object this user may see. Oracle's own are
        // left out (the user's own never is, so SYSTEM sees SYSTEM). A join and not an EXISTS for each account: on a server with 400
        // schemas and 2,400 tables 0.1 s instead of 0.8 s.
        public async Task<IEnumerable<DbDatabase>> GetDatabases(CancellationToken ct = default)
            => await _connection.QueryAsync<DbDatabase>(OracleCommands.Command(@"
SELECT name AS ""InternalId"", name AS ""Name""
FROM (
    SELECT user AS name, 0 AS place FROM sys.dual
    UNION ALL
    SELECT DISTINCT o.owner, 1
    FROM sys.all_objects o
    JOIN sys.all_users u ON u.username = o.owner
    WHERE u.oracle_maintained = 'N' AND o.owner <> user
)
ORDER BY place, name", ct: ct));

        // Without what is only another object's storage: nested tables (NESTED), overflow segments of index-organized tables (IOT_TYPE),
        // a text index's tables (SECONDARY) and a materialized view's own table, which is listed with the views. Tables in the recycle
        // bin are marked as dropped.
        public async Task<IEnumerable<DbTable>> GetTables(CancellationToken ct = default)
            => await _connection.QueryAsync<DbTable>(OracleCommands.Command(@"
SELECT t.owner AS ""DatabaseSchema"", t.table_name AS ""Name""
FROM sys.all_tables t
WHERE t.owner = :owner_name AND t.nested = 'NO' AND t.secondary = 'N' AND t.dropped = 'NO' AND (t.iot_type IS NULL OR t.iot_type = 'IOT')
  AND NOT EXISTS (SELECT 1 FROM sys.all_mviews m WHERE m.owner = t.owner AND m.container_name = t.table_name)
ORDER BY t.table_name", new { owner_name = _schema }, ct));

        public async Task<IEnumerable<DbView>> GetViews(CancellationToken ct = default)
            => await _connection.QueryAsync<DbView>(OracleCommands.Command(@"
SELECT owner AS ""DatabaseSchema"", view_name AS ""Name"" FROM sys.all_views WHERE owner = :owner_name
UNION ALL
SELECT owner, mview_name FROM sys.all_mviews WHERE owner = :owner_name
ORDER BY 2", new { owner_name = _schema }, ct));

        public Task<IEnumerable<DbProcedure>> GetStoredProcedures(CancellationToken ct = default) => RoutinesAsync("PROCEDURE", ProcedureType.Procedure, ct);

        public Task<IEnumerable<DbProcedure>> GetFunctions(CancellationToken ct = default) => RoutinesAsync("FUNCTION", ProcedureType.Function, ct);

        // Also with mistakes in them, and without a body.
        public async Task<IEnumerable<DbPackage>> GetPackages(CancellationToken ct = default)
            => await _connection.QueryAsync<DbPackage>(OracleCommands.Command(@"
SELECT owner AS ""DatabaseSchema"", object_name AS ""Name"" FROM sys.all_objects WHERE owner = :owner_name AND object_type = 'PACKAGE'
ORDER BY object_name", new { owner_name = _schema }, ct));

        // Those outside packages, also with mistakes in them (STATUS = 'INVALID').
        private async Task<IEnumerable<DbProcedure>> RoutinesAsync(string objectType, ProcedureType procedureType, CancellationToken ct)
            => await _connection.QueryAsync<DbProcedure>(OracleCommands.Command(@"
SELECT owner AS ""DatabaseSchema"", object_name AS ""Name"", :procedure_type AS ""ProcedureType""
FROM sys.all_objects
WHERE owner = :owner_name AND object_type = :type_name
ORDER BY object_name", new { owner_name = _schema, type_name = objectType, procedure_type = (int)procedureType }, ct));

        // A name that isn't a table gives three empty lists, as for the other servers. Three round trips: the driver returns one result
        // per statement.
        public async Task<TableDefinition> GetTableDefinition(string schema, string table, CancellationToken ct = default)
        {
            var names = new { owner_name = schema, object_name = table };
            var columns = await _connection.QueryAsync<OracleColumnRow>(OracleCommands.Command(ColumnsQuery, names, ct));
            return new TableDefinition
            {
                Columns = columns.Select(column => new TableColumn
                {
                    ColumnName = column.ColumnName,
                    DataType = OracleTypeText.Of(column),
                    IsNullable = column.Nullable == "Y"
                }).ToList(),
                Indexes = await _connection.QueryAsync<TableIndex>(OracleCommands.Command(IndexesQuery, names, ct)),
                Constraints = await _connection.QueryAsync<TableConstraint>(OracleCommands.Command(ConstraintsQuery, names, ct))
            };
        }

        // USER_GENERATED leaves out the columns Oracle makes for itself (an XMLTYPE's storage, an index on an expression) and keeps a
        // user's invisible ones, which HIDDEN_COLUMN would leave out too; those have no COLUMN_ID.
        private const string ColumnsQuery = @"
SELECT column_name AS ""ColumnName"", data_type AS ""DataType"", data_type_owner AS ""TypeOwner"", data_precision AS ""Precision"",
       data_scale AS ""Scale"", data_length AS ""DataLength"", char_length AS ""CharLength"", char_used AS ""CharUsed"", nullable AS ""Nullable""
FROM sys.all_tab_cols
WHERE owner = :owner_name AND table_name = :object_name AND user_generated = 'YES'
ORDER BY column_id NULLS LAST, internal_column_id";

        // IndexType's numbers (TableDefinition.cs). A constraint says which index it uses, whose name can be another. Without the
        // indexes Oracle makes for a CLOB or BLOB.
        private const string IndexesQuery = @"
SELECT i.index_name AS ""IndexName"", CASE i.uniqueness WHEN 'UNIQUE' THEN 1 ELSE 0 END AS ""IsUnique"",
       CASE WHEN c.primary_keys > 0 THEN 2 WHEN c.unique_keys > 0 THEN 3 WHEN i.uniqueness = 'UNIQUE' THEN 1 ELSE 0 END AS ""IndexType""
FROM sys.all_indexes i
LEFT JOIN (
    SELECT NVL(index_owner, owner) AS index_owner, index_name, COUNT(CASE constraint_type WHEN 'P' THEN 1 END) AS primary_keys,
           COUNT(CASE constraint_type WHEN 'U' THEN 1 END) AS unique_keys
    FROM sys.all_constraints
    WHERE owner = :owner_name AND table_name = :object_name AND constraint_type IN ('P', 'U') AND index_name IS NOT NULL
    GROUP BY NVL(index_owner, owner), index_name
) c ON c.index_owner = i.owner AND c.index_name = i.index_name
WHERE i.table_owner = :owner_name AND i.table_name = :object_name AND i.index_type <> 'LOB'
ORDER BY CASE WHEN c.primary_keys > 0 THEN 0 WHEN c.unique_keys > 0 THEN 1 WHEN i.uniqueness = 'UNIQUE' THEN 2 ELSE 3 END, i.index_name";

        // A column's NOT NULL is a check constraint too, with this condition; the column says it already.
        private const string ConstraintsQuery = @"
SELECT constraint_name AS ""ConstraintName"",
       CASE constraint_type WHEN 'P' THEN 'PRIMARY KEY' WHEN 'U' THEN 'UNIQUE' WHEN 'R' THEN 'FOREIGN KEY' ELSE 'CHECK' END AS ""ConstraintType""
FROM sys.all_constraints
WHERE owner = :owner_name AND table_name = :object_name AND constraint_type IN ('P', 'U', 'R', 'C')
  AND NOT (constraint_type = 'C' AND search_condition_vc IS NOT NULL AND REGEXP_LIKE(search_condition_vc, '^""[^""]+"" IS NOT NULL$'))
ORDER BY CASE constraint_type WHEN 'P' THEN 0 WHEN 'U' THEN 1 WHEN 'R' THEN 2 ELSE 3 END, constraint_name";

        // Until 2.21g and 2.21f.
        public Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default) => throw new FeatureNotAvailableException(ServerType.Oracle, DatabaseFeature.Diagram);
        public Task<CompletionSchema> GetCompletionSchema(CancellationToken ct = default) => throw new FeatureNotAvailableException(ServerType.Oracle, DatabaseFeature.Autocomplete);
        public Task<IReadOnlyList<IndexKey>> GetIndexKeys(IReadOnlyList<string> tables, CancellationToken ct = default) => throw new FeatureNotAvailableException(ServerType.Oracle, DatabaseFeature.Assistant);
    }
}
