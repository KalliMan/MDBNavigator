using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using Microsoft.Data.Sqlite;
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

        // connection: null when no file is open, as when the databases are listed.
        public SqliteSchemaReader(SqliteFolder folder, SqliteConnection? connection)
        {
            _folder = folder;
            _connection = connection;
        }

        public Task<IEnumerable<DbDatabase>> GetDatabases(CancellationToken ct = default)
            => Task.FromResult<IEnumerable<DbDatabase>>(_folder.Databases(ct).Select(name => new DbDatabase { InternalId = name, Name = name }).ToList());

        // Virtual tables (full-text search, R-tree) and the tables that they keep their data in are tables too.
        public Task<IEnumerable<DbTable>> GetTables(CancellationToken ct = default) => Objects<DbTable>("table", ct);

        public Task<IEnumerable<DbView>> GetViews(CancellationToken ct = default) => Objects<DbView>("view", ct);

        // From sqlite_schema and not from PRAGMA table_list, which looks into every view, and into every virtual table's own data.
        private Task<IEnumerable<T>> Objects<T>(string type, CancellationToken ct) where T : DbObjectBase
            => Read<IEnumerable<T>>(connection => connection.Query<T>(ObjectsQuery, new { Type = type }).ToList(), ct);

        // SQLite's own tables (sqlite_sequence, sqlite_stat1) last. No other name may begin like that.
        private const string ObjectsQuery = @"
SELECT 'main' AS DatabaseSchema, name AS Name
FROM sqlite_schema
WHERE type = @Type
ORDER BY name LIKE 'sqlite\_%' ESCAPE '\', name COLLATE NOCASE, name;";

        // SQLite has neither.
        public Task<IEnumerable<DbProcedure>> GetStoredProcedures(CancellationToken ct = default) => Task.FromResult<IEnumerable<DbProcedure>>([]);
        public Task<IEnumerable<DbProcedure>> GetFunctions(CancellationToken ct = default) => Task.FromResult<IEnumerable<DbProcedure>>([]);

        // A name that isn't a table gives three empty lists, as for PostgreSQL. So a view is never looked into here, which could fail
        // (a table of it is gone) or take long.
        public Task<TableDefinition> GetTableDefinition(string schema, string table, CancellationToken ct = default)
            => Read(connection =>
            {
                var found = schema == MainSchema
                    ? connection.QueryFirstOrDefault<TableRow>("SELECT name AS Name, sql AS Sql FROM sqlite_schema WHERE type = 'table' AND name = @Table;", new { Table = table })
                    : null;
                return found is null
                    ? new TableDefinition { Columns = [], Indexes = [], Constraints = [] }
                    : new TableDefinition
                    {
                        Columns = connection.Query<TableColumn>(ColumnsQuery, new { Table = found.Name }).ToList(),
                        Indexes = connection.Query<TableIndex>(IndexesQuery, new { Table = found.Name }).ToList(),
                        Constraints = SqliteTableConstraints.Read(found.Sql ?? "")
                    };
            }, ct);

        // The type as declared, with its length, and empty where none is. hidden 1: a virtual table's own helper columns; 2 and 3 are
        // generated columns. A primary key without an index of its own is the row's number, which is never null, whatever "notnull"
        // says; any other primary key takes nulls in SQLite unless it is declared NOT NULL.
        private const string ColumnsQuery = @"
SELECT name AS ColumnName, type AS DataType,
       ""notnull"" = 0 AND (pk = 0 OR EXISTS (SELECT 1 FROM pragma_index_list(@Table) WHERE origin = 'pk')) AS IsNullable
FROM pragma_table_xinfo(@Table)
WHERE hidden <> 1
ORDER BY cid;";

        // origin: pk and u for the index behind a primary key or a unique constraint, c for CREATE INDEX. A primary key that is the
        // row's number (INTEGER PRIMARY KEY) has no index.
        private const string IndexesQuery = @"
SELECT name AS IndexName, ""unique"" AS IsUnique,
       CASE origin WHEN 'pk' THEN 2 WHEN 'u' THEN 3 ELSE ""unique"" END AS IndexType
FROM pragma_index_list(@Table)
ORDER BY origin <> 'pk', origin <> 'u', ""unique"" DESC, name;";

        // The file's tables with their columns, and the foreign keys between them, in three reads. SqliteDiagram chooses the tables,
        // keeps the limits and drops the keys that can't be drawn. The keys are read last, and only of the tables that are drawn.
        public Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default)
            => Read(connection =>
            {
                var chosen = SqliteDiagram.Choose(connection.Query<SqliteDiagramTableRow>(DiagramTablesQuery));
                var columns = connection.Query<SqliteDiagramColumnRow>(DiagramColumnsQuery,
                    new { Tables = Json(chosen.Select(table => table.Name)), Rows = SqliteDiagram.MaxColumnRows + 1 }).ToList();
                var (tables, truncated) = SqliteDiagram.Tables(columns);
                var keys = connection.Query<SqliteDiagramKeyRow>(DiagramKeysQuery, new { Tables = Json(tables.Select(table => table.Name)) });
                return new DatabaseDiagram
                {
                    Tables = tables,
                    ForeignKeys = SqliteDiagram.ForeignKeys(tables, chosen, keys),
                    // Also by the chosen tables: one of them without column rows would hide that there are more.
                    Truncated = truncated || chosen.Count > SqliteDiagram.MaxTables
                };
            }, ct);

        // Names go into a query as one JSON text, which json_each makes a table of, in the same order.
        private static string Json(IEnumerable<string> names) => JsonSerializer.Serialize(names);

        // In the tree's order, without SQLite's own tables.
        private const string DiagramTablesQuery = @"
SELECT name AS Name, sql AS Sql
FROM sqlite_schema
WHERE type = 'table' AND name NOT LIKE 'sqlite\_%' ESCAPE '\'
ORDER BY name COLLATE NOCASE, name;";

        // Type and IsNullable as in ColumnsQuery. pk: the column's place in the primary key, or 0.
        private const string DiagramColumnsQuery = @"
SELECT t.value AS TableName, c.name AS Name, c.type AS DataType,
       c.""notnull"" = 0 AND (c.pk = 0 OR EXISTS (SELECT 1 FROM pragma_index_list(t.value) WHERE origin = 'pk')) AS IsNullable,
       c.pk > 0 AS IsPrimaryKey
FROM json_each(@Tables) AS t
JOIN pragma_table_xinfo(t.value) AS c
ORDER BY t.key, c.cid
LIMIT @Rows;";

        // A key keeps the other table's and its columns' names as they were typed; here they are looked up, so they come back as that
        // table spells them. NOCASE is how SQLite compares names: A to Z only, so É and é are two tables. A key that names no
        // columns means the primary key's, in the primary key's order (q). ORDER BY id DESC: as declared.
        // c: the columns are read once. Joined to the keys directly, the PRAGMA lists all of a table's columns again for every key
        // that points to it, and 20,000 keys to a table with 2,000 columns took 15 seconds.
        private const string DiagramKeysQuery = @"
WITH p AS MATERIALIZED (SELECT value COLLATE NOCASE AS name FROM json_each(@Tables)),
     c AS MATERIALIZED (SELECT t.value AS tab, x.name COLLATE NOCASE AS name, x.pk AS pk FROM json_each(@Tables) AS t JOIN pragma_table_xinfo(t.value) AS x)
SELECT t.value AS TableName, k.id AS Id, k.""from"" AS ColumnName, k.""to"" IS NULL AS ToPrimaryKey, p.name AS ToTable, coalesce(c.name, q.name) AS ToColumn
FROM json_each(@Tables) AS t
JOIN pragma_foreign_key_list(t.value) AS k
LEFT JOIN p ON p.name = k.""table""
LEFT JOIN c ON c.tab = p.name AND c.name = k.""to""
LEFT JOIN c AS q ON k.""to"" IS NULL AND q.tab = p.name AND q.pk = k.seq + 1
ORDER BY t.key, k.id DESC, k.seq;";

        public Task<CompletionSchema> GetCompletionSchema(CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.Autocomplete);

        private Task<T> Read<T>(Func<SqliteConnection, T> read, CancellationToken ct)
            => SqliteReads.Run(_connection ?? throw new ArgumentException("No database is chosen."), read, ct);

        private sealed class TableRow
        {
            public string Name { get; init; } = "";
            public string? Sql { get; init; }
        }
    }
}
