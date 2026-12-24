using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using Microsoft.Data.Sqlite;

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

        public Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.Diagram);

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
