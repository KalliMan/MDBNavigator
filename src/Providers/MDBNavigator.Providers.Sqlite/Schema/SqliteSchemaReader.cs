using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Text.Json;

namespace MDBNavigator.Providers.Sqlite
{
    // The databases are the folder's files. A file has no schemas; "databaseSchema" is SQLite's own name for the opened file, main,
    // which its SQL accepts in front of a table's name.
    internal sealed class SqliteSchemaReader : ISchemaReader
    {
        internal const string MainSchema = "main";

        private readonly SqliteFolder _folder;
        private readonly SqliteConnection? _connection;
        private readonly SqliteWorkReads? _work;

        // connection: null when no file is open, as when the databases are listed.
        // work: for the columns of views and virtual tables. Left out when no file is open, and in tests of the rest.
        public SqliteSchemaReader(SqliteFolder folder, SqliteConnection? connection, SqliteWorkReads? work = null)
        {
            _folder = folder;
            _connection = connection;
            _work = work;
        }

        // How long the list for autocomplete waits for the columns of views and virtual tables. An ordinary view needs less than a millisecond.
        // Another value only in a test.
        internal TimeSpan TimeForViews { get; init; } = TimeSpan.FromSeconds(2);

        public Task<IEnumerable<DbDatabase>> GetDatabases(CancellationToken ct = default)
            => Task.FromResult<IEnumerable<DbDatabase>>(_folder.Databases(ct).Select(name => new DbDatabase { InternalId = name, Name = name }).ToList());

        // Virtual tables (full-text search, R-tree) and the tables that they keep their data in are tables too.
        public Task<IEnumerable<DbTable>> GetTables(CancellationToken ct = default) => Objects<DbTable>("table", ct);

        public Task<IEnumerable<DbView>> GetViews(CancellationToken ct = default) => Objects<DbView>("view", ct);

        // From sqlite_schema and not from PRAGMA table_list, which looks into every view, and into every virtual table's own data.
        private Task<IEnumerable<T>> Objects<T>(string type, CancellationToken ct) where T : DbObjectBase
            => Read<IEnumerable<T>>(connection => connection.Query<T>(ObjectsQuery, new { Type = type }).ToList(), ct);

        // SQLite's own tables (sqlite_sequence, sqlite_stat1) last. No other name may begin like that. CAST: a changed file can have a blob there.
        private const string ObjectsQuery = @"
SELECT 'main' AS DatabaseSchema, CAST(name AS TEXT) AS Name
FROM sqlite_schema
WHERE type = @Type
ORDER BY name LIKE 'sqlite\_%' ESCAPE '\', name COLLATE NOCASE, name;";

        // SQLite has neither.
        public Task<IEnumerable<DbProcedure>> GetStoredProcedures(CancellationToken ct = default) => Task.FromResult<IEnumerable<DbProcedure>>([]);
        public Task<IEnumerable<DbProcedure>> GetFunctions(CancellationToken ct = default) => Task.FromResult<IEnumerable<DbProcedure>>([]);

        // A name that isn't a table gives three empty lists, as for PostgreSQL. So a view is never looked into here, which could fail
        // (a table of it is gone) or take long. A virtual table's columns are read on a SqliteWork, because its module could do both.
        public async Task<TableDefinition> GetTableDefinition(string schema, string table, CancellationToken ct = default)
        {
            var (definition, isVirtual) = await Read(connection =>
            {
                var found = schema == MainSchema
                    ? connection.QueryFirstOrDefault<TableRow>("SELECT name AS Name, CAST(sql AS TEXT) AS Sql FROM sqlite_schema WHERE type = 'table' AND name = @Table;", new { Table = table })
                    : null;
                if (found is null)
                {
                    return (Empty(), false);
                }
                if (SqliteVirtualTable.NeedsWork(connection, found.Name, found.Sql))
                {
                    return (Empty(), true);
                }
                return (new TableDefinition
                {
                    Columns = connection.Query<TableColumn>(ColumnsQuery, new { Table = found.Name }).ToList(),
                    Indexes = connection.Query<TableIndex>(IndexesQuery, new { Table = found.Name }).ToList(),
                    Constraints = SqliteTableConstraints.Read(found.Sql ?? "")
                }, false);
            }, ct);
            if (isVirtual)
            {
                // It has no indexes and no constraints.
                definition.Columns = await Work.RowsAsync(VirtualColumnsQuery, table, row => new TableColumn
                {
                    ColumnName = raw.sqlite3_column_text(row, 0).utf8_to_string(),
                    DataType = raw.sqlite3_column_text(row, 1).utf8_to_string(),
                    IsNullable = raw.sqlite3_column_int(row, 2) != 0
                }, ct);
            }
            return definition;

            static TableDefinition Empty() => new() { Columns = [], Indexes = [], Constraints = [] };
        }

        private SqliteWorkReads Work => _work ?? throw new ArgumentException("No database is chosen.");

        private const string VirtualColumnsQuery = "SELECT name, type, \"notnull\" = 0 FROM temp.pragma_table_xinfo(?1) WHERE hidden <> 1 ORDER BY cid;";

        // The type as declared, with its length, and empty where none is. hidden 1: a virtual table's own helper columns; 2 and 3 are
        // generated columns. A primary key without an index of its own is the row's number, which is never null, whatever "notnull"
        // says; any other primary key takes nulls in SQLite unless it is declared NOT NULL.
        private const string ColumnsQuery = @"
SELECT name AS ColumnName, type AS DataType,
       ""notnull"" = 0 AND (pk = 0 OR EXISTS (SELECT 1 FROM temp.pragma_index_list(@Table) WHERE origin = 'pk')) AS IsNullable
FROM temp.pragma_table_xinfo(@Table)
WHERE hidden <> 1
ORDER BY cid;";

        // origin: pk and u for the index behind a primary key or a unique constraint, c for CREATE INDEX. A primary key that is the
        // row's number (INTEGER PRIMARY KEY) has no index.
        private const string IndexesQuery = @"
SELECT name AS IndexName, ""unique"" AS IsUnique,
       CASE origin WHEN 'pk' THEN 2 WHEN 'u' THEN 3 ELSE ""unique"" END AS IndexType
FROM temp.pragma_index_list(@Table)
ORDER BY origin <> 'pk', origin <> 'u', ""unique"" DESC, name;";

        // The file's tables with their columns, and the foreign keys between them, in three reads. SqliteDiagram chooses the tables,
        // keeps the limits and drops the keys that can't be drawn. The keys are read last, and only of the tables that are drawn.
        public Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default)
            => Read(connection =>
            {
                // Nothing is drawn of a file with such names: see SqliteVirtualTable.
                var isOdd = SqliteVirtualTable.Look(connection) == SqliteVirtualTable.Catalog.OddNames;
                var chosen = isOdd ? [] : SqliteDiagram.Choose(connection.Query<SqliteDiagramTableRow>(DiagramTablesQuery));
                var columns = connection.Query<SqliteDiagramColumnRow>(DiagramColumnsQuery,
                    new { Tables = Json(chosen.Select(table => table.Name)), Rows = SqliteDiagram.MaxColumnRows + 1 }).ToList();
                var (tables, truncated) = SqliteDiagram.Tables(chosen, columns);
                var unasked = chosen.Where(table => SqliteForeignKeys.AreTooMany(table.Sql)).Select(table => table.Name).ToHashSet(StringComparer.Ordinal);
                var keys = connection.Query<SqliteDiagramKeyRow>(DiagramKeysQuery,
                    new { Tables = Json(tables.Select(table => table.Name)), Unasked = Json(tables.Select(table => table.Name).Where(unasked.Contains)) });
                var (foreignKeys, keysTruncated) = SqliteDiagram.ForeignKeys(tables, chosen, keys);
                return new DatabaseDiagram
                {
                    Tables = tables,
                    ForeignKeys = foreignKeys,
                    // Also by the chosen tables: one of them without column rows would hide that there are more.
                    Truncated = isOdd || truncated || keysTruncated || unasked.Count > 0 || chosen.Count > SqliteDiagram.MaxTables
                };
            }, ct);

        // Names go into a query as one JSON text, which json_each makes a table of, in the same order.
        // temp. stands in front of it and of the pragma_ functions, in every query of the provider: a table of the file with such a name would be read
        // in the function's place, and a virtual one started, on the request's thread. SQLite looks for a temporary table only then, and there is none.
        private static string Json(IEnumerable<string> names) => JsonSerializer.Serialize(names);

        // In the tree's order, without SQLite's own tables.
        private const string DiagramTablesQuery = @"
SELECT name AS Name, CAST(sql AS TEXT) AS Sql
FROM sqlite_schema
WHERE type = 'table' AND name NOT LIKE 'sqlite\_%' ESCAPE '\'
ORDER BY name COLLATE NOCASE, name;";

        // Type and IsNullable as in ColumnsQuery. pk: the column's place in the primary key, or 0. TableAt: the table's place in the list, and not
        // its name, which SQLite would hold once for each column: 2 GB for one of a million characters. For the same reason the index
        // is looked for once a table.
        private const string DiagramColumnsQuery = @"
WITH t AS MATERIALIZED (
    SELECT key AS at, value AS name, EXISTS (SELECT 1 FROM temp.pragma_index_list(value) WHERE origin = 'pk') AS has_index FROM temp.json_each(@Tables))
SELECT t.at AS TableAt, c.name AS Name, c.type AS DataType,
       c.""notnull"" = 0 AND (c.pk = 0 OR t.has_index) AS IsNullable,
       c.pk > 0 AS IsPrimaryKey
FROM t
JOIN temp.pragma_table_xinfo(t.name) AS c
ORDER BY t.at, c.cid
LIMIT @Rows;";

        // A key keeps the other table's and its columns' names as they were typed; here they are looked up, and come back as the places of the table
        // in the list and of the column in its table. NOCASE is how SQLite compares names: A to Z only, so É and é are two tables. A key that names no
        // columns means the primary key's, in the primary key's order (q). ORDER BY id DESC: as declared.
        // c: the columns are read once. Joined to the keys directly, the PRAGMA lists all of a table's columns again for every key
        // that points to it, and 20,000 keys to a table with 2,000 columns took 15 seconds.
        private const string DiagramKeysQuery = @"
WITH t AS MATERIALIZED (SELECT key AS at, value COLLATE NOCASE AS name FROM temp.json_each(@Tables)),
     c AS MATERIALIZED (SELECT t.at AS tab, x.cid AS at, x.name COLLATE NOCASE AS name, x.pk AS pk FROM t JOIN temp.pragma_table_xinfo(t.name) AS x)
SELECT t.at AS TableAt, k.id AS Id, f.at AS ColumnAt, k.""to"" IS NULL AS ToPrimaryKey, p.at AS ToTableAt, coalesce(c.at, q.at) AS ToColumnAt
FROM (SELECT at, name FROM t WHERE name COLLATE BINARY NOT IN (SELECT value FROM temp.json_each(@Unasked))) AS t
JOIN temp.pragma_foreign_key_list(t.name) AS k
LEFT JOIN c AS f ON f.tab = t.at AND f.name = k.""from""
LEFT JOIN t AS p ON p.name = k.""table""
LEFT JOIN c ON c.tab = p.at AND c.name = k.""to""
LEFT JOIN c AS q ON k.""to"" IS NULL AND q.tab = p.at AND q.pk = k.seq + 1
ORDER BY t.at, k.id DESC, k.seq;";

        public async Task<CompletionSchema> GetCompletionSchema(CancellationToken ct = default)
        {
            var tables = await Read(SqliteCompletion.ReadTables, ct);
            if (!tables.HasMore || _work is null)
            {
                return SqliteCompletion.Schema(tables, new Dictionary<string, List<CompletionColumn>>());
            }
            var (columns, isCut, isForNow) = await SqliteViewColumns.ReadAsync(_work, tables, TimeForViews, ct);
            return SqliteCompletion.Schema(tables, columns, isCut, isForNow);
        }

        // Only ordinary tables are asked: the PRAGMA would look into a view, which fails when a table of it is gone, and start a virtual table's
        // module, on the request's thread. Neither has indexes. Nothing is asked in a file whose names can't be told apart (SqliteVirtualTable).
        public async Task<IReadOnlyList<IndexKey>> GetIndexKeys(IReadOnlyList<string> tables, CancellationToken ct = default)
            => tables.Count == 0 ? [] : await Read<IReadOnlyList<IndexKey>>(connection =>
            {
                if (SqliteVirtualTable.Look(connection) == SqliteVirtualTable.Catalog.OddNames)
                {
                    return [];
                }
                var ordinary = connection.Query<string>(OrdinaryTablesQuery, new { Tables = Json(tables) }).ToList();
                return connection.Query<IndexKeyRow>(IndexKeysQuery, new { Tables = Json(ordinary) }).Select(row => new IndexKey
                {
                    Schema = MainSchema,
                    Table = row.Table,
                    Name = row.Name,
                    Kind = row.Kind,
                    Key = row.Key,
                    // SQLite tells that there is a condition, but not which.
                    Condition = row.IsPartial ? "" : null
                }).ToList();
            }, ct);

        private const string OrdinaryTablesQuery = $@"
SELECT t.value
FROM temp.json_each(@Tables) AS t
WHERE EXISTS (SELECT 1 FROM sqlite_schema AS s WHERE s.type = 'table' AND s.name = t.value AND {SqliteVirtualTable.IsOrdinarySql})
ORDER BY t.key;";

        // The second half is for INTEGER PRIMARY KEY, which has no index of its own: without it the AI would think that the table can't be
        // searched by its id. The key of an index on an expression has no name.
        private const string IndexKeysQuery = @"
SELECT * FROM (
    SELECT t.value AS ""Table"", l.name AS Name,
           CASE WHEN l.origin = 'pk' THEN 'primary key' WHEN l.""unique"" THEN 'unique index' ELSE 'index' END AS Kind,
           x.name || CASE WHEN x.""desc"" THEN ' DESC' ELSE '' END AS ""Key"", l.partial AS IsPartial, t.key AS TableAt, x.seqno AS KeyAt
    FROM temp.json_each(@Tables) t, temp.pragma_index_list(t.value) l, temp.pragma_index_xinfo(l.name) x
    WHERE x.key = 1
    UNION ALL
    SELECT t.value, 'rowid', 'primary key', c.name, 0, t.key, 0
    FROM temp.json_each(@Tables) t, temp.pragma_table_xinfo(t.value) c
    WHERE c.pk > 0 AND NOT EXISTS (SELECT 1 FROM temp.pragma_index_list(t.value) WHERE origin = 'pk')
)
ORDER BY TableAt, Kind <> 'primary key', Name, KeyAt;";

        private Task<T> Read<T>(Func<SqliteConnection, T> read, CancellationToken ct)
            => SqliteReads.Run(_connection ?? throw new ArgumentException("No database is chosen."), read, ct);

        private sealed class IndexKeyRow
        {
            public string Table { get; init; } = "";
            public string Name { get; init; } = "";
            public string Kind { get; init; } = "";
            public string? Key { get; init; }
            public bool IsPartial { get; init; }
        }

        private sealed class TableRow
        {
            public string Name { get; init; } = "";
            public string? Sql { get; init; }
        }
    }
}
