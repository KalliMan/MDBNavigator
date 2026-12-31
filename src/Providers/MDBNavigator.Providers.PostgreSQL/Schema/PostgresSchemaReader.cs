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

        // Only the databases this user may connect to: opening any other one fails (e.g. the demo's "postgres", where
        // demo_reader has no CONNECT), and a tree node that can only show an error is no use. A superuser sees all.
        public async Task<IEnumerable<DbDatabase>> GetDatabases(CancellationToken ct = default)
            => await _connection.QueryAsync<DbDatabase>(PostgresCommands.Command(
                @"SELECT oid AS InternalId, datname AS Name FROM pg_database
                  WHERE datistemplate = false AND has_database_privilege(datname, 'CONNECT')
                  ORDER BY oid DESC;", ct: ct));

        public async Task<IEnumerable<DbTable>> GetTables(CancellationToken ct = default)
            => await _connection.QueryAsync<DbTable>(PostgresCommands.Command(
                // A partition has a parent of the kind 'p'; a table that only inherits (INHERITS) has an ordinary one.
                @"SELECT T.TABLE_SCHEMA AS DATABASESCHEMA, T.TABLE_NAME AS NAME,
                         EXISTS (SELECT 1
                                 FROM pg_catalog.pg_inherits I
                                 JOIN pg_catalog.pg_class P ON P.oid = I.inhparent AND P.relkind = 'p'
                                 JOIN pg_catalog.pg_class C ON C.oid = I.inhrelid
                                 JOIN pg_catalog.pg_namespace N ON N.oid = C.relnamespace
                                 WHERE N.nspname = T.TABLE_SCHEMA AND C.relname = T.TABLE_NAME) AS ISPARTITION
                  FROM INFORMATION_SCHEMA.TABLES T
                  WHERE TABLE_SCHEMA NOT IN ('pg_catalog', 'information_schema')
                    AND TABLE_TYPE = 'BASE TABLE'
                  ORDER BY TABLE_SCHEMA, TABLE_NAME", ct: ct));

        public async Task<TableDefinition> GetTableDefinition(string schema, string table, CancellationToken ct = default)
        {
            // DATA_TYPE says only 'USER-DEFINED' for an enum and 'ARRAY' for any array, and gives a domain's base type:
            // those three get the type's own name instead (mpaa_rating, text[], year), as the diagram shows them.
            var query = @"
SELECT C.COLUMN_NAME AS ColumnName,
       CASE WHEN C.DOMAIN_NAME IS NOT NULL THEN C.DOMAIN_NAME
            WHEN C.DATA_TYPE IN ('USER-DEFINED', 'ARRAY') THEN FORMAT_TYPE(A.ATTTYPID, NULL)
            ELSE C.DATA_TYPE
       END AS DataType,
       CASE WHEN C.IS_NULLABLE = 'YES' THEN CAST(1 AS BIT) ELSE CAST(0 AS BIT) END AS ISNULLABLE,
       C.CHARACTER_MAXIMUM_LENGTH AS MAXLENGTH
FROM INFORMATION_SCHEMA.COLUMNS C
JOIN PG_NAMESPACE N ON N.NSPNAME = C.TABLE_SCHEMA
JOIN PG_CLASS T ON T.RELNAMESPACE = N.OID AND T.RELNAME = C.TABLE_NAME
JOIN PG_ATTRIBUTE A ON A.ATTRELID = T.OID AND A.ATTNAME = C.COLUMN_NAME
WHERE C.TABLE_SCHEMA = @SCHEMA AND C.TABLE_NAME = @TABLE ORDER BY C.ORDINAL_POSITION;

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

        // A diagram of a thousand boxes is unreadable and slow to lay out, so it takes the first tables by schema and name.
        private const int MaxDiagramTables = 200;
        // The columns are read in one statement; this bounds it. A table cut by the limit is dropped whole.
        private const int MaxDiagramColumnRows = 20_000;
        // Joins the column names of a key in the statement, so no array mapping is needed.
        private const char KeyColumnSeparator = (char)31;

        public async Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default)
        {
            // Partitions are left out: the partitioned parent stands for them. Views have no keys.
            // The aliases carry no underscores because Dapper matches names as they are.
            var columnRows = (await _connection.QueryAsync<DiagramColumnRow>(PostgresCommands.Command(@"
select n.nspname as schemaname, c.relname as tablename, a.attname as columnname,
       pg_catalog.format_type(a.atttypid, a.atttypmod) as datatype,
       not a.attnotnull as isnullable,
       coalesce(a.attnum = any(pk.conkey), false) as isprimarykey
from pg_catalog.pg_class c
join pg_catalog.pg_namespace n on n.oid = c.relnamespace
join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
left join pg_catalog.pg_constraint pk on pk.conrelid = c.oid and pk.contype = 'p'
where c.relkind in ('r', 'p') and not c.relispartition
  and n.nspname not in ('pg_catalog', 'information_schema')
  and n.nspname not like 'pg\_toast%' and n.nspname not like 'pg\_temp%'
order by n.nspname, c.relname, a.attnum
limit @limit;", new { limit = MaxDiagramColumnRows + 1 }, ct))).ToList();

            // conparentid = 0: only keys that were declared where they stand. The copies PostgreSQL makes in a partitioned
            // table's partitions (and in the partitions of a table that is referenced) have a parent constraint and are left
            // out: the key of the partitioned table already stands for them. A key declared on a partition itself is kept
            // here, and is lifted to the partition's partitioned table below (Pagila does this for payment).
            var keyRows = (await _connection.QueryAsync<DiagramForeignKeyRow>(PostgresCommands.Command(@"
select con.conname as name,
       fn.nspname as fromschema, fc.relname as fromtable,
       (select string_agg(a.attname, chr(31) order by k.ord)
          from unnest(con.conkey) with ordinality as k(attnum, ord)
          join pg_catalog.pg_attribute a on a.attrelid = con.conrelid and a.attnum = k.attnum) as fromcolumns,
       tn.nspname as toschema, tc.relname as totable,
       (select string_agg(a.attname, chr(31) order by k.ord)
          from unnest(con.confkey) with ordinality as k(attnum, ord)
          join pg_catalog.pg_attribute a on a.attrelid = con.confrelid and a.attnum = k.attnum) as tocolumns
from pg_catalog.pg_constraint con
join pg_catalog.pg_class fc on fc.oid = con.conrelid
join pg_catalog.pg_namespace fn on fn.oid = fc.relnamespace
join pg_catalog.pg_class tc on tc.oid = con.confrelid
join pg_catalog.pg_namespace tn on tn.oid = tc.relnamespace
where con.contype = 'f' and con.conparentid = 0
order by fn.nspname, fc.relname, con.conname;", ct: ct))).ToList();

            // Which table each partition belongs to, to lift keys to the diagram's tables. A small list (partitions only),
            // walked in C#: a recursive query would say the same in more words.
            var partitionParents = (await _connection.QueryAsync<DiagramPartitionRow>(PostgresCommands.Command(@"
select cn.nspname as childschema, c.relname as childname, pn.nspname as parentschema, p.relname as parentname
from pg_catalog.pg_inherits i
join pg_catalog.pg_class c on c.oid = i.inhrelid
join pg_catalog.pg_namespace cn on cn.oid = c.relnamespace
join pg_catalog.pg_class p on p.oid = i.inhparent
join pg_catalog.pg_namespace pn on pn.oid = p.relnamespace
where c.relispartition;", ct: ct)))
                .ToDictionary(r => (r.ChildSchema, r.ChildName), r => (r.ParentSchema, r.ParentName));

            // The rows come ordered by table, so a table is a run of rows.
            var tables = new List<DiagramTable>();
            for (var i = 0; i < columnRows.Count;)
            {
                var j = i;
                while (j < columnRows.Count && columnRows[j].SchemaName == columnRows[i].SchemaName && columnRows[j].TableName == columnRows[i].TableName)
                {
                    j++;
                }

                tables.Add(new DiagramTable
                {
                    Schema = columnRows[i].SchemaName,
                    Name = columnRows[i].TableName,
                    Columns = columnRows.GetRange(i, j - i).Select(r => new DiagramColumn
                    {
                        Name = r.ColumnName,
                        DataType = r.DataType,
                        IsNullable = r.IsNullable,
                        IsPrimaryKey = r.IsPrimaryKey
                    }).ToList()
                });
                i = j;
            }

            var truncated = false;
            if (columnRows.Count > MaxDiagramColumnRows)
            {
                // The extra row proves the last table may be cut short: drop it whole.
                tables.RemoveAt(tables.Count - 1);
                truncated = true;
            }
            if (tables.Count > MaxDiagramTables)
            {
                tables.RemoveRange(MaxDiagramTables, tables.Count - MaxDiagramTables);
                truncated = true;
            }

            // A partition is not a box of the diagram; its partitioned table is. A key that starts or ends at a partition is
            // drawn at the top-most partitioned table (partitions can have partitions). Partitions usually declare the same
            // key each, so lifted keys that say the same are one: the first by name stays, and its name is the tooltip's.
            var columnsOf = tables.ToDictionary(t => (t.Schema, t.Name), t => t.Columns.Select(c => c.Name).ToHashSet());
            var all = keyRows.Select(k => new DiagramForeignKey
            {
                Name = k.Name,
                FromSchema = k.FromSchema,
                FromTable = k.FromTable,
                FromColumns = k.FromColumns.Split(KeyColumnSeparator),
                ToSchema = k.ToSchema,
                ToTable = k.ToTable,
                ToColumns = k.ToColumns.Split(KeyColumnSeparator)
            }).ToList();
            var foreignKeys = new List<DiagramForeignKey>();
            var liftedCandidates = new List<DiagramForeignKey>();
            foreach (var key in all)
            {
                var (fromSchema, fromTable) = TopmostTable(partitionParents, key.FromSchema, key.FromTable);
                var (toSchema, toTable) = TopmostTable(partitionParents, key.ToSchema, key.ToTable);
                if (fromSchema == key.FromSchema && fromTable == key.FromTable && toSchema == key.ToSchema && toTable == key.ToTable)
                {
                    foreignKeys.Add(key);
                    continue;
                }
                // A partition has the columns of its partitioned table under the same names, so this only guards.
                if (!columnsOf.TryGetValue((fromSchema, fromTable), out var fromColumns) || !key.FromColumns.All(fromColumns.Contains)
                    || !columnsOf.TryGetValue((toSchema, toTable), out var toColumns) || !key.ToColumns.All(toColumns.Contains))
                {
                    continue;
                }
                liftedCandidates.Add(new DiagramForeignKey
                {
                    Name = key.Name,
                    FromSchema = fromSchema,
                    FromTable = fromTable,
                    FromColumns = key.FromColumns,
                    ToSchema = toSchema,
                    ToTable = toTable,
                    ToColumns = key.ToColumns
                });
            }

            string Signature(DiagramForeignKey k)
                => string.Join('\u001f', new[] { k.FromSchema, k.FromTable }.Concat(k.FromColumns).Append("\u001e").Concat(new[] { k.ToSchema, k.ToTable }).Concat(k.ToColumns));
            // A key declared on the partitioned table itself wins over a lifted one that says the same.
            var seen = foreignKeys.Select(Signature).ToHashSet();
            foreach (var key in liftedCandidates.OrderBy(k => k.Name, StringComparer.Ordinal))
            {
                if (seen.Add(Signature(key)))
                {
                    foreignKeys.Add(key);
                }
            }

            var kept = tables.Select(t => (t.Schema, t.Name)).ToHashSet();
            foreignKeys = foreignKeys
                .Where(k => kept.Contains((k.FromSchema, k.FromTable)) && kept.Contains((k.ToSchema, k.ToTable)))
                .OrderBy(k => k.FromSchema, StringComparer.Ordinal).ThenBy(k => k.FromTable, StringComparer.Ordinal).ThenBy(k => k.Name, StringComparer.Ordinal)
                .ToList();

            return new DatabaseDiagram { Tables = tables, ForeignKeys = foreignKeys, Truncated = truncated };
        }

        // The table a partition stands for: up the partition's parents until one is not a partition itself. The count
        // stops a loop that no real catalog has.
        private static (string Schema, string Name) TopmostTable(IReadOnlyDictionary<(string, string), (string, string)> partitionParents, string schema, string name)
        {
            var current = (schema, name);
            for (var depth = 0; depth < 100 && partitionParents.TryGetValue(current, out var parent); depth++)
            {
                current = parent;
            }
            return current;
        }

        public async Task<IEnumerable<DbProcedure>> GetStoredProcedures(CancellationToken ct = default) => await GetProceduresInternal("PROCEDURE", ct);

        public async Task<IEnumerable<DbProcedure>> GetFunctions(CancellationToken ct = default) => await GetProceduresInternal("FUNCTION", ct);

        public async Task<IEnumerable<DbView>> GetViews(CancellationToken ct = default)
            => await _connection.QueryAsync<DbView>(PostgresCommands.Command(
                "SELECT table_schema AS DatabaseSchema, table_name AS Name " +
                "FROM information_schema.tables " +
                "WHERE table_schema NOT IN ('pg_catalog', 'information_schema') AND table_type = 'VIEW' " +
                "ORDER BY table_schema, table_name", ct: ct));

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

        // The search path's schemas first, in its order, then the others: a cap must not cut public.film and leave the film of
        // another schema, which the editor would then offer for a plain film.
        private const string SearchPathFirst = "pg_catalog.array_position((select pg_catalog.current_schemas(false)), n.nspname) nulls last";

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
                $@"select n.nspname as schema, c.relname as name,
                         case when c.relkind in ('v', 'm') then 'view' else 'table' end as kind, c.relispartition as ispartition,
                         a.attname as columnname, pg_catalog.format_type(a.atttypid, a.atttypmod) as datatype
                  from pg_catalog.pg_class c
                  join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                  left join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
                  where c.relkind in ('r', 'p', 'v', 'm', 'f')
                    and n.nspname not in ('pg_catalog', 'information_schema')
                    and n.nspname not like 'pg\_toast%' and n.nspname not like 'pg\_temp%'
                  order by {SearchPathFirst}, n.nspname, c.relname, a.attnum
                  limit @Limit;", new { Limit = MaxCompletionColumns + 1 }, ct))).ToList();

            // GROUP BY: overloads are listed once.
            var functionRows = (await _connection.QueryAsync<CompletionFunction>(PostgresCommands.Command(
                $@"select n.nspname as schema, p.proname as name,
                         case when p.prokind = 'p' then 'procedure' else 'function' end as kind
                  from pg_catalog.pg_proc p
                  join pg_catalog.pg_namespace n on n.oid = p.pronamespace
                  where n.nspname not in ('pg_catalog', 'information_schema')
                    and n.nspname not like 'pg\_toast%' and n.nspname not like 'pg\_temp%'
                  group by 1, 2, 3
                  order by {SearchPathFirst}, 1, 2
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
                    relations.Add(new CompletionRelation { Schema = row.Schema, Name = row.Name, Kind = row.Kind, IsPartition = row.IsPartition, Columns = columns });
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

        // An index that isn't valid (CREATE INDEX CONCURRENTLY failed or still runs) is used by no query, so it isn't listed. The bit of
        // indoption is DESC; pg_get_indexdef doesn't write it when it is asked for one key. The keys after indnkeyatts are INCLUDE's.
        public async Task<IReadOnlyList<IndexKey>> GetIndexKeys(IReadOnlyList<string> tables, CancellationToken ct = default)
            => tables.Count == 0 ? [] : (await _connection.QueryAsync<IndexKey>(PostgresCommands.Command(
                @"select n.nspname as schema, t.relname as ""table"", i.relname as name,
                         case when x.indisprimary then 'primary key' when x.indisunique then 'unique index' else 'index' end as kind,
                         nullif(am.amname, 'btree') as method,
                         pg_catalog.pg_get_indexdef(x.indexrelid, k.n, true)
                           || case when k.n <= x.indnkeyatts and (x.indoption[k.n - 1] & 1) = 1 then ' DESC' else '' end as key,
                         k.n > x.indnkeyatts as isincluded,
                         pg_catalog.pg_get_expr(x.indpred, x.indrelid, true) as condition
                  from pg_catalog.pg_index x
                  join pg_catalog.pg_class t on t.oid = x.indrelid
                  join pg_catalog.pg_class i on i.oid = x.indexrelid
                  join pg_catalog.pg_namespace n on n.oid = t.relnamespace
                  join pg_catalog.pg_am am on am.oid = i.relam
                  cross join lateral generate_series(1, x.indnatts::int) as k(n)
                  where t.relname = any(@Tables) and x.indisvalid
                  order by 1, 2, not x.indisprimary, 3, k.n;", new { Tables = tables.ToArray() }, ct))).ToList();

        private sealed class CompletionRow
        {
            public string Schema { get; set; } = "";
            public string Name { get; set; } = "";
            public string Kind { get; set; } = "";
            public bool IsPartition { get; set; }
            public string? ColumnName { get; set; }
            public string? DataType { get; set; }
        }
    }
}
