using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using Oracle.ManagedDataAccess.Client;
using System.Data;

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

        // The tables of the tree, and the foreign keys between them; OracleDiagram keeps the caps and drops the keys that can't be drawn.
        public async Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default)
        {
            var tables = (await GetTables(ct)).Take(OracleDiagram.MaxTables + 1).Select(table => table.Name).ToList();
            if (tables.Count == 0)
            {
                return new DatabaseDiagram { Tables = [], ForeignKeys = [], Truncated = false };
            }
            // Always the same number of names, filled up with the last one: the server takes 0.6 to 1.5 s to parse the keys' query for each
            // new number of them, and with one number it does that once.
            var names = new { owner_name = _schema, tables = tables.Concat(Enumerable.Repeat(tables[^1], OracleDiagram.MaxTables + 1 - tables.Count)), max_rows = OracleDiagram.MaxColumnRows + 1 };
            var columns = (await _connection.QueryAsync<OracleColumnRow>(OracleCommands.Command(DiagramColumnsQuery, names, ct))).ToList();
            var keys = (await _connection.QueryAsync<OracleDiagramKeyRow>(OracleCommands.Command(DiagramKeysQuery, names, ct))).ToList();
            return OracleDiagram.Build(_schema, tables, columns, keys);
        }

        // As CompletionColumnsQuery, of the diagram's tables only.
        private const string DiagramColumnsQuery = @"
SELECT table_name AS ""TableName"", column_name AS ""ColumnName"", data_type AS ""DataType"", data_type_owner AS ""TypeOwner"", data_precision AS ""Precision"",
       data_scale AS ""Scale"", data_length AS ""DataLength"", char_length AS ""CharLength"", char_used AS ""CharUsed"", nullable AS ""Nullable""
FROM sys.all_tab_cols
WHERE owner = :owner_name AND table_name IN :tables AND user_generated = 'YES'
ORDER BY table_name, column_id NULLS LAST, internal_column_id
FETCH FIRST :max_rows ROWS ONLY";

        // What a foreign key points to is found in OracleDiagram, among the same rows: joining both views a second time took about a
        // second longer when the server saw the query first.
        private const string DiagramKeysQuery = @"
SELECT c.table_name AS ""TableName"", c.constraint_name AS ""Name"", c.constraint_type AS ""Type"", c.r_owner AS ""TargetOwner"", c.r_constraint_name AS ""TargetName"",
       k.column_name AS ""ColumnName""
FROM sys.all_constraints c
JOIN sys.all_cons_columns k ON k.owner = c.owner AND k.constraint_name = c.constraint_name AND k.table_name = c.table_name
WHERE c.owner = :owner_name AND c.table_name IN :tables AND c.constraint_type IN ('P', 'U', 'R')
ORDER BY c.table_name, c.constraint_name, k.position";

        private const int MaxCompletionColumns = 50_000;
        private const int MaxCompletionFunctions = 5_000;
        // Of all packages together: big applications have packages with hundreds of them.
        private const int MaxCompletionMembers = 20_000;

        // The open schema's names, as the tree lists them; the schema is the only one, as for MySQL. The columns are read apart and joined here.
        // On a schema with 1,100 tables of 51 columns and 200 packages of 30 procedures each query took between 0.1 and 1.1 s.
        public async Task<CompletionSchema> GetCompletionSchema(CancellationToken ct = default)
        {
            var tables = (await GetTables(ct)).Select(table => (table.Name, Kind: "table"));
            var views = (await GetViews(ct)).Select(view => (view.Name, Kind: "view"));
            var relations = tables.Concat(views).ToList();
            var columns = (await _connection.QueryAsync<OracleColumnRow>(OracleCommands.Command(CompletionColumnsQuery,
                new { owner_name = _schema, max_rows = MaxCompletionColumns + 1 }, ct))).ToList();
            var routines = (await _connection.QueryAsync<RoutineRow>(OracleCommands.Command(CompletionRoutinesQuery,
                new { owner_name = _schema, max_rows = MaxCompletionFunctions + 1 }, ct))).ToList();
            var members = (await _connection.QueryAsync<MemberRow>(OracleCommands.Command(CompletionMembersQuery,
                new { owner_name = _schema, max_rows = MaxCompletionMembers + 1 }, ct))).ToList();

            var columnsOf = columns.Take(MaxCompletionColumns)
                .GroupBy(column => column.TableName, StringComparer.Ordinal)
                .ToDictionary(table => table.Key, table => table.Select(column => new CompletionColumn { Name = column.ColumnName, DataType = OracleTypeText.Of(column) }).ToList(), StringComparer.Ordinal);
            var membersOf = members.Take(MaxCompletionMembers)
                .GroupBy(member => member.PackageName, StringComparer.Ordinal)
                .ToDictionary(package => package.Key, package => package.Select(member => new CompletionMember { Name = member.Name, Kind = member.Kind }).ToList(), StringComparer.Ordinal);
            // The relations' cap is the columns', as for MySQL.
            var listed = relations.Take(MaxCompletionColumns)
                .Select(relation => new CompletionRelation { Schema = _schema, Name = relation.Name, Kind = relation.Kind, Columns = columnsOf.GetValueOrDefault(relation.Name) ?? [] })
                .ToList();
            var functions = routines.Take(MaxCompletionFunctions)
                .Select(routine => new CompletionFunction
                {
                    Schema = _schema,
                    Name = routine.Name,
                    Kind = routine.Kind,
                    Members = routine.Kind == "package" ? membersOf.GetValueOrDefault(routine.Name) ?? [] : null
                })
                .ToList();
            return new CompletionSchema
            {
                SearchPath = [_schema],
                Schemas = [_schema],
                Relations = listed,
                Functions = functions,
                // FILM and "Film" are two names; the editor knows that one without quotes is in capitals.
                CaseSensitive = true,
                Truncated = relations.Count > MaxCompletionColumns || columns.Count > MaxCompletionColumns || routines.Count > MaxCompletionFunctions
                    || members.Count > MaxCompletionMembers,
                NamesInQuotes = listed.SelectMany(relation => relation.Columns.Select(column => column.Name).Prepend(relation.Name))
                    .Concat(functions.SelectMany(routine => (routine.Members ?? []).Select(member => member.Name).Prepend(routine.Name)))
                    .Append(_schema)
                    .Where(OracleIdentifier.NeedsQuotes)
                    .Distinct(StringComparer.Ordinal)
                    .ToList()
            };
        }

        // As ColumnsQuery, of every table and view of the schema.
        private const string CompletionColumnsQuery = @"
SELECT table_name AS ""TableName"", column_name AS ""ColumnName"", data_type AS ""DataType"", data_type_owner AS ""TypeOwner"", data_precision AS ""Precision"",
       data_scale AS ""Scale"", data_length AS ""DataLength"", char_length AS ""CharLength"", char_used AS ""CharUsed"", nullable AS ""Nullable""
FROM sys.all_tab_cols
WHERE owner = :owner_name AND user_generated = 'YES'
ORDER BY table_name, column_id NULLS LAST, internal_column_id
FETCH FIRST :max_rows ROWS ONLY";

        private const string CompletionRoutinesQuery = @"
SELECT object_name AS ""Name"", LOWER(object_type) AS ""Kind""
FROM sys.all_objects
WHERE owner = :owner_name AND object_type IN ('PROCEDURE', 'FUNCTION', 'PACKAGE')
ORDER BY object_name
FETCH FIRST :max_rows ROWS ONLY";

        // What a package's specification declares. A package with mistakes in its specification has none here, only itself (a row without a
        // PROCEDURE_NAME). A function has an argument at place 0, what it returns.
        private const string CompletionMembersQuery = @"
SELECT p.object_name AS ""PackageName"", p.procedure_name AS ""Name"",
       CASE WHEN COUNT(a.position) > 0 THEN 'function' ELSE 'procedure' END AS ""Kind""
FROM sys.all_procedures p
LEFT JOIN sys.all_arguments a ON a.owner = p.owner AND a.object_id = p.object_id AND a.subprogram_id = p.subprogram_id AND a.position = 0 AND a.data_level = 0
WHERE p.owner = :owner_name AND p.object_type = 'PACKAGE' AND p.procedure_name IS NOT NULL
GROUP BY p.object_name, p.procedure_name
ORDER BY p.object_name, p.procedure_name
FETCH FIRST :max_rows ROWS ONLY";

        // Only of the open schema's tables, but also indexes that somebody else owns. Without those that no query uses: invisible, unusable, or on
        // a function that is disabled. A materialized view's are here too, under its name.
        public async Task<IReadOnlyList<IndexKey>> GetIndexKeys(IReadOnlyList<string> tables, CancellationToken ct = default)
        {
            if (tables.Count == 0)
            {
                return [];
            }
            var names = new { owner_name = _schema, tables };
            var keys = (await _connection.QueryAsync<IndexKeyRow>(OracleCommands.Command(IndexKeysQuery, names, ct))).ToList();
            var expressions = keys.Any(key => key.IsExpression == 1) ? await ReadExpressionsAsync(tables, ct) : [];
            return keys.Select(key => new IndexKey
            {
                Schema = _schema,
                Table = key.TableName,
                // Another owner can have an index of the same name on the same table, and the two mustn't count as one.
                Name = key.IndexOwner == _schema ? key.IndexName : $"{key.IndexOwner}.{key.IndexName}",
                Kind = key.IsPrimary == 1 ? "primary key" : key.IsUnique == 1 ? "unique index" : "index",
                Method = key.Method,
                Key = KeyText(key.IsExpression == 1 ? expressions.GetValueOrDefault((key.IndexOwner, key.IndexName, key.Position)) : key.ColumnName, key)
            }).ToList();
        }

        // A descending key is an expression to Oracle, of only the column's name: "LEN".
        private static string? KeyText(string? text, IndexKeyRow key)
        {
            if (text is null)
            {
                return null;
            }
            var isName = key.IsExpression == 1 && text.Length > 2 && text[0] == '"' && text.IndexOf('"', 1) == text.Length - 1;
            return (isName ? text[1..^1] : text) + (key.IsDescending == 1 ? " DESC" : "");
        }

        // COLUMN_EXPRESSION is a LONG, which must be asked for with its limit before the query, and can't be joined or compared in SQL.
        private async Task<Dictionary<(string Owner, string Index, int Position), string>> ReadExpressionsAsync(IReadOnlyList<string> tables, CancellationToken ct)
        {
            var found = new Dictionary<(string, string, int), string>();
            await using var command = _connection.CreateCommand();
            command.CommandText = $@"
SELECT index_owner, index_name, column_position, column_expression
FROM sys.all_ind_expressions
WHERE table_owner = :owner_name AND table_name IN ({string.Join(", ", tables.Select((_, index) => $":table_{index}"))})";
            command.BindByName = true;
            command.CommandTimeout = OracleCommands.TimeoutSeconds;
            command.InitialLONGFetchSize = MaxExpressionChars;
            command.Parameters.Add("owner_name", OracleDbType.Varchar2, _schema, ParameterDirection.Input);
            for (var index = 0; index < tables.Count; index++)
            {
                command.Parameters.Add($"table_{index}", OracleDbType.Varchar2, tables[index], ParameterDirection.Input);
            }
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (!reader.IsDBNull(3))
                {
                    found[(reader.GetString(0), reader.GetString(1), Convert.ToInt32(reader.GetValue(2)))] = reader.GetString(3);
                }
            }
            return found;
        }

        // The assistant's text keeps 200 of them (AssistantIndexText).
        private const int MaxExpressionChars = 1_000;

        // A constraint names its index, which can have another name and needn't be unique.
        private const string IndexKeysQuery = @"
SELECT i.table_name AS ""TableName"", i.owner AS ""IndexOwner"", i.index_name AS ""IndexName"", c.column_position AS ""Position"", c.column_name AS ""ColumnName"",
       CASE WHEN p.index_name IS NULL THEN 0 ELSE 1 END AS ""IsPrimary"", CASE i.uniqueness WHEN 'UNIQUE' THEN 1 ELSE 0 END AS ""IsUnique"",
       CASE WHEN i.index_type LIKE '%BITMAP' THEN 'bitmap' WHEN i.index_type LIKE '%DOMAIN' THEN LOWER(i.ityp_name)
            WHEN i.index_type LIKE '%/REV' THEN 'reverse key' WHEN i.index_type LIKE 'IOT%' THEN 'index-organized table' END AS ""Method"",
       CASE c.descend WHEN 'DESC' THEN 1 ELSE 0 END AS ""IsDescending"",
       CASE WHEN e.column_name IS NULL THEN 0 ELSE 1 END AS ""IsExpression""
FROM sys.all_indexes i
JOIN sys.all_ind_columns c ON c.index_owner = i.owner AND c.index_name = i.index_name
LEFT JOIN (
    SELECT DISTINCT NVL(index_owner, owner) AS index_owner, index_name
    FROM sys.all_constraints
    WHERE owner = :owner_name AND constraint_type = 'P' AND table_name IN :tables
) p ON p.index_owner = i.owner AND p.index_name = i.index_name
LEFT JOIN sys.all_tab_cols e ON e.owner = i.table_owner AND e.table_name = i.table_name AND e.column_name = c.column_name AND e.user_generated = 'NO' AND e.virtual_column = 'YES'
WHERE i.table_owner = :owner_name AND i.table_name IN :tables AND i.index_type <> 'LOB'
  AND i.visibility = 'VISIBLE' AND i.status <> 'UNUSABLE' AND (i.funcidx_status IS NULL OR i.funcidx_status = 'ENABLED')
ORDER BY i.table_name, CASE WHEN p.index_name IS NULL THEN 1 ELSE 0 END, i.index_name, i.owner, c.column_position";

        private sealed class RoutineRow
        {
            public string Name { get; init; } = "";
            public string Kind { get; init; } = "";
        }

        private sealed class MemberRow
        {
            public string PackageName { get; init; } = "";
            public string Name { get; init; } = "";
            public string Kind { get; init; } = "";
        }

        private sealed class IndexKeyRow
        {
            public string TableName { get; init; } = "";
            public string IndexOwner { get; init; } = "";
            public string IndexName { get; init; } = "";
            public int Position { get; init; }
            public string ColumnName { get; init; } = "";
            public int IsPrimary { get; init; }
            public int IsUnique { get; init; }
            public string? Method { get; init; }
            public int IsDescending { get; init; }
            public int IsExpression { get; init; }
        }
    }
}
