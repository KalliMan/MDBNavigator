using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using MDBNavigator.Providers.PostgreSQL.Models;
using Npgsql;

namespace MDBNavigator.Providers.PostgreSQL
{
    internal sealed class PostgresSchemaReader : ISchemaReader
    {
        private readonly NpgsqlConnection _connection;

        public PostgresSchemaReader(NpgsqlConnection connection)
        {
            _connection = connection;
        }

        public async Task<IEnumerable<DbDatabase>> GetDatabases(CancellationToken ct = default)
            => await _connection.QueryAsync<DbDatabase>(PostgresCommands.Command(
                "SELECT oid AS InternalId, datname AS Name FROM pg_database WHERE datistemplate = false ORDER BY oid DESC;", ct: ct));

        public async Task<IEnumerable<DbTable>> GetTables(CancellationToken ct = default)
            => await _connection.QueryAsync<DbTable>(PostgresCommands.Command(
                @"SELECT TABLE_SCHEMA AS DATABASESCHEMA, TABLE_NAME AS NAME
                  FROM INFORMATION_SCHEMA.TABLES
                  WHERE TABLE_SCHEMA NOT IN ('pg_catalog', 'information_schema')
                    AND TABLE_TYPE = 'BASE TABLE'
                  ORDER BY TABLE_SCHEMA", ct: ct));

        public async Task<TableDefinition> GetTableDefinition(string schema, string table, CancellationToken ct = default)
        {
            var query = @"
SELECT COLUMN_NAME AS ColumnName, DATA_TYPE AS DataType,
       CASE WHEN IS_NULLABLE = 'YES' THEN CAST(1 AS BIT) ELSE CAST(0 AS BIT) END AS ISNULLABLE,
       CHARACTER_MAXIMUM_LENGTH AS MAXLENGTH
FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_SCHEMA = @SCHEMA AND TABLE_NAME = @TABLE ORDER BY ORDINAL_POSITION;

SELECT I.RELNAME AS IndexName,
       IDX.INDISUNIQUE AS IsUnique,
       CASE WHEN C.CONTYPE = 'p' THEN 2
            WHEN C.CONTYPE = 'u' THEN 3
            WHEN IDX.INDISUNIQUE THEN 1
            ELSE 0
       END AS IndexType
FROM PG_INDEX IDX
JOIN PG_CLASS I ON I.OID = IDX.INDEXRELID
JOIN PG_CLASS T ON T.OID = IDX.INDRELID
JOIN PG_NAMESPACE N ON N.OID = T.RELNAMESPACE
LEFT JOIN LATERAL (
    SELECT CONTYPE FROM PG_CONSTRAINT
    WHERE CONINDID = I.OID
    ORDER BY CASE WHEN CONTYPE = 'p' THEN 0 WHEN CONTYPE = 'u' THEN 1 ELSE 2 END
    LIMIT 1
) C ON TRUE
WHERE N.NSPNAME = @SCHEMA AND T.RELNAME = @TABLE;

SELECT con.conname AS ConstraintName,
       CASE con.contype WHEN 'p' THEN 'PRIMARY KEY' WHEN 'f' THEN 'FOREIGN KEY'
                        WHEN 'u' THEN 'UNIQUE' WHEN 'c' THEN 'CHECK'
                        WHEN 'n' THEN 'NOT NULL' ELSE 'OTHER' END AS ConstraintType
FROM pg_catalog.pg_constraint con
JOIN pg_catalog.pg_class rel ON rel.oid = con.conrelid
JOIN pg_catalog.pg_namespace nsp ON nsp.oid = con.connamespace
WHERE nsp.nspname = @SCHEMA AND rel.relname = @TABLE;";

            var multi = await _connection.QueryMultipleAsync(PostgresCommands.Command(query, new { Schema = schema, Table = table }, ct));
            return new TableDefinition
            {
                Columns = await multi.ReadAsync<TableColumn>(),
                Indexes = await multi.ReadAsync<TableIndex>(),
                Constraints = await multi.ReadAsync<TableConstraint>()
            };
        }

        public async Task<IEnumerable<DbProcedure>> GetStoredProcedures(CancellationToken ct = default) => await GetProceduresInternal("PROCEDURE", ct);

        public async Task<IEnumerable<DbProcedure>> GetFunctions(CancellationToken ct = default) => await GetProceduresInternal("FUNCTION", ct);

        public async Task<IEnumerable<DbView>> GetViews(CancellationToken ct = default)
            => await _connection.QueryAsync<DbView>(PostgresCommands.Command(
                "SELECT table_schema AS DatabaseSchema, table_name AS Name " +
                "FROM information_schema.tables " +
                "WHERE table_schema NOT IN ('pg_catalog', 'information_schema') AND table_type = 'VIEW' " +
                "ORDER BY table_schema", ct: ct));

        private async Task<IEnumerable<DbProcedure>> GetProceduresInternal(string type, CancellationToken ct)
        {
            // DISTINCT: overloads are listed once; their definitions/drop scripts cover all overloads.
            var raw = await _connection.QueryAsync<ProcedureRaw>(PostgresCommands.Command(
                "SELECT DISTINCT routine_schema As DatabaseSchema, routine_name As Name, routine_type AS ProcedureType " +
                "FROM information_schema.routines " +
                "WHERE routine_schema NOT IN ('pg_catalog', 'information_schema') AND routine_type = @Type " +
                "ORDER BY routine_schema, routine_name",
                new { Type = type }, ct));

            return raw.Select(p => new DbProcedure
            {
                DatabaseSchema = p.DatabaseSchema,
                Name = p.Name,
                ProcedureType = p.ProcedureType switch
                {
                    "FUNCTION" => ProcedureType.Function,
                    "PROCEDURE" => ProcedureType.Procedure,
                    _ => ProcedureType.Unknown
                }
            });
        }

        // Caps keep the answer small for a huge database; the editor works with what it gets and the answer says so.
        private const int MaxCompletionColumns = 50_000;
        private const int MaxCompletionFunctions = 5_000;

        public async Task<CompletionSchema> GetCompletionSchema(CancellationToken ct = default)
        {
            // array_to_string, not a string[]: it needs no Npgsql array mapping through Dapper. chr(31) cannot occur in a schema name that matters here.
            var searchPathText = await _connection.ExecuteScalarAsync<string?>(PostgresCommands.Command(
                "select array_to_string(current_schemas(false), chr(31));", ct: ct));
            var searchPath = string.IsNullOrEmpty(searchPathText) ? new List<string>() : searchPathText.Split('\u001f').ToList();

            // System schemas are left out on purpose: they hold the built-in functions and catalogs, which are noise in a list of one's own names.
            var schemas = (await _connection.QueryAsync<string>(PostgresCommands.Command(
                @"select n.nspname
                  from pg_catalog.pg_namespace n
                  where n.nspname not in ('pg_catalog', 'information_schema')
                    and n.nspname not like 'pg\_toast%' and n.nspname not like 'pg\_temp%'
                  order by n.nspname;", ct: ct))).ToList();

            // One row per column; a relation without columns still gives one row (null column), so it is listed.
            var rows = (await _connection.QueryAsync<CompletionRow>(PostgresCommands.Command(
                @"select n.nspname as schema, c.relname as name,
                         case when c.relkind in ('v', 'm') then 'view' else 'table' end as kind,
                         a.attname as columnname, pg_catalog.format_type(a.atttypid, a.atttypmod) as datatype
                  from pg_catalog.pg_class c
                  join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                  left join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
                  where c.relkind in ('r', 'p', 'v', 'm', 'f')
                    and n.nspname not in ('pg_catalog', 'information_schema')
                    and n.nspname not like 'pg\_toast%' and n.nspname not like 'pg\_temp%'
                  order by n.nspname, c.relname, a.attnum
                  limit @Limit;", new { Limit = MaxCompletionColumns + 1 }, ct))).ToList();

            // DISTINCT: overloads are listed once.
            var functionRows = (await _connection.QueryAsync<CompletionFunction>(PostgresCommands.Command(
                @"select distinct n.nspname as schema, p.proname as name,
                         case when p.prokind = 'p' then 'procedure' else 'function' end as kind
                  from pg_catalog.pg_proc p
                  join pg_catalog.pg_namespace n on n.oid = p.pronamespace
                  where n.nspname not in ('pg_catalog', 'information_schema')
                    and n.nspname not like 'pg\_toast%' and n.nspname not like 'pg\_temp%'
                  order by 1, 2
                  limit @Limit;", new { Limit = MaxCompletionFunctions + 1 }, ct))).ToList();

            var truncated = rows.Count > MaxCompletionColumns || functionRows.Count > MaxCompletionFunctions;
            if (rows.Count > MaxCompletionColumns) rows.RemoveAt(rows.Count - 1);
            if (functionRows.Count > MaxCompletionFunctions) functionRows.RemoveAt(functionRows.Count - 1);

            // The rows arrive ordered, so a relation's rows are neighbours.
            var relations = new List<CompletionRelation>();
            string? currentSchema = null, currentName = null;
            List<CompletionColumn>? columns = null;
            foreach (var row in rows)
            {
                if (columns == null || row.Schema != currentSchema || row.Name != currentName)
                {
                    columns = new List<CompletionColumn>();
                    relations.Add(new CompletionRelation { Schema = row.Schema, Name = row.Name, Kind = row.Kind, Columns = columns });
                    currentSchema = row.Schema;
                    currentName = row.Name;
                }
                if (row.ColumnName != null)
                    columns.Add(new CompletionColumn { Name = row.ColumnName, DataType = row.DataType ?? "" });
            }

            return new CompletionSchema
            {
                SearchPath = searchPath,
                Schemas = schemas,
                Relations = relations,
                Functions = functionRows,
                Truncated = truncated
            };
        }

        private sealed class CompletionRow
        {
            public string Schema { get; set; } = "";
            public string Name { get; set; } = "";
            public string Kind { get; set; } = "";
            public string? ColumnName { get; set; }
            public string? DataType { get; set; }
        }
    }
}
