using Dapper;
using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using static MDBNavigator.Providers.Sqlite.SqliteIdentifier;

namespace MDBNavigator.Providers.Sqlite
{
    // Scripts for the tree's menu. The templates are here; the definitions are the texts SQLite keeps, made runnable by
    // SqliteDefinitionScript.
    // Names have no schema in front, as in SQLite's own texts, so a script works in every file. The request's schema is always main
    // (SqliteSchemaReader): any other is refused.
    internal sealed class SqliteScriptGenerator : IScriptGenerator
    {
        private const int MaxTablesNamed = 20;

        private readonly SqliteConnection? _connection;
        private readonly TimeSpan? _readLimit;

        // connection: null when no file is open. The scripts that read the catalog then have nothing to read.
        // readLimit: another one than SqliteReads' only in a test.
        public SqliteScriptGenerator(SqliteConnection? connection, TimeSpan? readLimit = null)
        {
            _connection = connection;
            _readLimit = readLimit;
        }

        public string GetTopNTableRecordsScript(string schema, string table, int? recordsNumber)
            => SqliteDefinitionScript.Checked($"SELECT * FROM {InMain(schema, table)}{(recordsNumber is > -1 ? $" LIMIT {recordsNumber}" : "")};");

        // An integer primary key is the row's number: SQLite gives the next one to a row without a value.
        public string GetCreateNewTableScript(string schema)
        {
            InMain(schema);
            return """
                CREATE TABLE "MyTable"
                (
                    "Id" integer PRIMARY KEY
                );
                """.ReplaceLineEndings("\n");
        }

        // SQLite has no CREATE OR REPLACE VIEW.
        public string GetCreateViewScript(string schema)
        {
            InMain(schema);
            return """
                CREATE VIEW "MyView" AS
                SELECT 1 AS "Id", 'your query here' AS "Name";
                """.ReplaceLineEndings("\n");
        }

        public string GetDropViewScript(string schema, string name) => SqliteDefinitionScript.Checked($"DROP VIEW {InMain(schema, name)};");

        // Reads the catalog, unlike the other types': SQLite deletes a table's rows before it drops it, and the foreign keys of other
        // tables act on that. A DROP that empties other tables too has to say so.
        public string GetDropTableScript(string schema, string table)
        {
            var script = $"DROP TABLE {InMain(schema, table)};";
            // Read is over when it returns, so nothing waits here.
            return Read(connection =>
            {
                var name = FindTable(connection, table);
                if (DropRefusal(connection, name) is { } refusal)
                {
                    return $"-- SQLite refuses this: {InComment(refusal)}.\n{SqliteDefinitionScript.AsComment(script)}";
                }

                var touched = connection.Query<(string Table, bool IsDeleted, bool HasTriggers)>(DependentsQuery, new { Table = name }).AsList();
                return Warning("deletes", "ON DELETE CASCADE", touched.Where(row => row.IsDeleted))
                    + Warning("changes", "SET NULL, SET DEFAULT or ON UPDATE CASCADE", touched.Where(row => !row.IsDeleted))
                    + (touched.Any(row => row.HasTriggers) ? "-- Triggers of these tables can run too, and change more.\n" : "")
                    + SqliteDefinitionScript.Checked(script);
            }, CancellationToken.None).GetAwaiter().GetResult();

            static string Warning(string does, string action, IEnumerable<(string Table, bool IsDeleted, bool HasTriggers)> rows)
            {
                var tables = rows.Select(row => InComment(Quote(row.Table))).ToList();
                var more = tables.Count > MaxTablesNamed ? $" and {tables.Count - MaxTablesNamed} more" : "";
                return tables.Count == 0 ? ""
                    : $"-- This also {does} rows in: {string.Join(", ", tables.Take(MaxTablesNamed))}{more} (foreign keys with {action}).\n";
            }
        }

        public Task<string> GetCreateTableScript(string schema, string table, CancellationToken ct = default)
        {
            InMain(schema, table);
            return Read(connection =>
            {
                var name = FindTable(connection, table);
                return SqliteDefinitionScript.Table(Texts(connection, name), IsMadeBySqlite(connection, name));
            }, ct);
        }

        public Task<string> GetViewDefinition(string schema, string name, CancellationToken ct = default)
        {
            InMain(schema, name);
            return Read(connection =>
            {
                var texts = Texts(connection, Find(connection, "view", name) ?? throw new DatabaseObjectNotFoundException($"View {name} was not found."));
                return SqliteDefinitionScript.View(name, texts);
            }, ct);
        }

        // Every column that takes a value, each with its default: SQLite has no DEFAULT in an INSERT. NULL gives an integer primary key
        // the next number. In any other primary key (id int, integer primary key desc) SQLite keeps the NULL, in as many rows as you
        // like, so a comment asks for a value.
        public Task<string> GetInsertTableScript(string schema, string table, CancellationToken ct = default)
        {
            var quoted = InMain(schema, table);
            return Read(connection =>
            {
                var name = FindTable(connection, table);
                var columns = connection.Query<(string Name, string? Default, bool IsNullKey)>(ColumnsQuery, new { Table = name }).AsList();
                var script = $"INSERT INTO {quoted} ({string.Join(", ", columns.Select(column => Quote(column.Name)))})\n"
                    + $"VALUES ({string.Join(", ", columns.Select(column => SqliteDefinitionScript.Default(column.Default)))});";
                // A virtual table's inner table. sqlite_sequence and sqlite_stat1 take rows.
                if (IsMadeBySqlite(connection, name) && !IsReserved(name))
                {
                    return "-- SQLite refuses this: only the virtual table that this table belongs to may change it.\n" + SqliteDefinitionScript.AsComment(script);
                }
                var keys = columns.Where(column => column.IsNullKey).Select(column => InComment(Quote(column.Name))).ToList();
                return (keys.Count == 0 ? "" : $"-- Put a value in: {string.Join(", ", keys)}. SQLite doesn't number this primary key, and would keep the NULL.\n")
                    + SqliteDefinitionScript.Checked(script);
            }, ct);
        }

        // SQLite has neither procedures nor functions of the user's, and the tree has no folder for them.
        public string GetCreateStoredProcedureScript(string schema) => throw NotAvailable();
        public string GetCreateFunctionScript(string schema) => throw NotAvailable();
        public Task<string> GetProcedureDefinition(string schema, string name, CancellationToken ct = default) => throw NotAvailable();
        public Task<string> GetDropProcedureScript(string schema, string name, CancellationToken ct = default) => throw NotAvailable();

        private static FeatureNotAvailableException NotAvailable() => new(ServerType.SQLite, DatabaseFeature.Scripts);

        // The table or view first, then its indexes and triggers as they were made. The index behind a primary key or a unique
        // constraint has no text. NOCASE: a trigger keeps its table's name as it was typed in the trigger.
        private const string TextsQuery = @"
SELECT sql
FROM sqlite_schema
WHERE sql IS NOT NULL AND sql <> '' AND ((type IN ('table', 'view') AND name = @Name) OR (type IN ('index', 'trigger') AND tbl_name = @Name COLLATE NOCASE))
ORDER BY type NOT IN ('table', 'view'), type, rowid;";

        // hidden 1: a virtual table's own helper columns; 2 and 3: generated columns. None of them takes a value.
        // The last column: a part of the primary key that takes NULL. Only a key that is the row's number has no index.
        private const string ColumnsQuery = @"
SELECT name, dflt_value, pk > 0 AND ""notnull"" = 0 AND dflt_value IS NULL AND EXISTS (SELECT 1 FROM pragma_index_list(@Table) WHERE origin = 'pk')
FROM pragma_table_xinfo(@Table)
WHERE hidden = 0
ORDER BY cid;";

        // The tables whose rows go or change when all rows of this one are deleted, through any number of keys, without itself:
        // gone: ON DELETE CASCADE, from table to table.
        // changed: the columns that a key sets to NULL or to their default, and those that follow them by ON UPDATE. By column: most ON
        // UPDATE CASCADE keys point to an id that doesn't change here. A generated column can be computed from a changed one, so all of
        // the table's count as changed too: a table more may be named, none is left out.
        // The names are compared as SQLite does. Without the virtual tables: they have no foreign keys, and asking about one whose module
        // isn't in this build is an error.
        private const string DependentsQuery = @"
WITH RECURSIVE
tables(name) AS MATERIALIZED (SELECT name FROM sqlite_schema WHERE type = 'table' AND sql NOT LIKE 'CREATE VIRTUAL TABLE %'),
keys(child, id, seq, col, parent, target, on_delete, on_update) AS MATERIALIZED (
    SELECT t.name, f.id, f.seq, f.""from"", f.""table"", f.""to"", f.on_delete, f.on_update
    FROM tables t JOIN pragma_foreign_key_list(t.name) f
    WHERE f.on_delete IN ('CASCADE', 'SET NULL', 'SET DEFAULT') OR f.on_update IN ('CASCADE', 'SET NULL', 'SET DEFAULT')),
gone(name) AS (
    SELECT @Table
    UNION
    SELECT k.child FROM gone JOIN keys k ON k.parent = gone.name COLLATE NOCASE WHERE k.on_delete = 'CASCADE'),
primaries(name, seq, col) AS MATERIALIZED (
    SELECT t.name, c.pk - 1, c.name FROM tables t JOIN pragma_table_info(t.name) c
    WHERE c.pk > 0 AND EXISTS (SELECT 1 FROM keys WHERE target IS NULL)),
follows(child, id, seq, parent, target, on_update) AS MATERIALIZED (
    SELECT k.child, k.id, k.seq, k.parent, coalesce(k.target, p.col), k.on_update
    FROM keys k LEFT JOIN primaries p ON k.target IS NULL AND p.name = k.parent COLLATE NOCASE AND p.seq = k.seq
    WHERE k.on_update IN ('CASCADE', 'SET NULL', 'SET DEFAULT')),
changed(name, col) AS (
    SELECT k.child, k.col FROM gone JOIN keys k ON k.parent = gone.name COLLATE NOCASE WHERE k.on_delete IN ('SET NULL', 'SET DEFAULT')
    UNION
    SELECT k.child, k.col
    FROM changed JOIN follows f ON f.parent = changed.name COLLATE NOCASE AND f.target = changed.col COLLATE NOCASE
    JOIN keys k ON k.child = f.child AND k.id = f.id AND (k.seq = f.seq OR f.on_update <> 'CASCADE')
    UNION
    SELECT changed.name, c.name FROM changed JOIN pragma_table_xinfo(changed.name) c WHERE c.hidden IN (2, 3)),
touched(name, is_deleted) AS (SELECT name, 1 FROM gone UNION SELECT name, 0 FROM changed)
SELECT name, is_deleted, name COLLATE NOCASE IN (SELECT tbl_name FROM sqlite_schema WHERE type = 'trigger')
FROM touched
WHERE name <> @Table
ORDER BY name COLLATE NOCASE, name;";

        private static List<string> Texts(SqliteConnection connection, string name)
            => connection.Query<string>(TextsQuery, new { Name = name }).AsList();

        // Every table and view has a text. A damaged or crafted file can list something else as one, and that isn't found.
        private static string? Find(SqliteConnection connection, string type, string name)
            => connection.QueryFirstOrDefault<string?>("SELECT name FROM sqlite_schema WHERE type = @Type AND name = @Name AND sql IS NOT NULL AND sql <> '';", new { Type = type, Name = name });

        private static string FindTable(SqliteConnection connection, string table)
            => Find(connection, "table", table) ?? throw new DatabaseObjectNotFoundException($"Table {table} was not found.");

        // Names that nobody else can give: "object name reserved for internal use".
        private static bool IsReserved(string name) => name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase);

        // Also the tables in which a virtual table keeps its data. Only SQLite knows them, and it says so to a DROP.
        private static bool IsMadeBySqlite(SqliteConnection connection, string table)
            => IsReserved(table) || DropRefusal(connection, table)?.EndsWith("may not be dropped", StringComparison.Ordinal) == true;

        // What SQLite has against dropping the table, or null. The statement is prepared, which runs nothing.
        // Without foreign keys meanwhile: with them, preparing also compiles the DELETE of the table's rows, with every key, trigger and
        // view that hangs on it. A small file can make that take gigabytes and minutes, and nothing ends it.
        private static string? DropRefusal(SqliteConnection connection, string table)
        {
            var database = connection.Handle!;
            SqliteException.ThrowExceptionForRC(raw.sqlite3_db_config(database, raw.SQLITE_DBCONFIG_ENABLE_FKEY, 0, out _), database);
            try
            {
                var result = raw.sqlite3_prepare_v2(database, $"DROP TABLE {Quote(table)};", out var statement);
                using (statement)
                {
                    if (result == raw.SQLITE_ERROR)
                    {
                        return raw.sqlite3_errmsg(database).utf8_to_string();
                    }
                    SqliteException.ThrowExceptionForRC(result, database);
                    return null;
                }
            }
            finally
            {
                // As SqliteFileConnection opens every file.
                raw.sqlite3_db_config(database, raw.SQLITE_DBCONFIG_ENABLE_FKEY, 1, out _);
            }
        }

        private static string InMain(string schema, string name)
        {
            InMain(schema);
            return QuoteInput(name, nameof(name));
        }

        private static void InMain(string schema)
        {
            if (schema != SqliteSchemaReader.MainSchema)
            {
                throw new ArgumentException("A SQLite file has one schema: main.", nameof(schema));
            }
        }

        private SqliteConnection Connection() => _connection ?? throw new ArgumentException("No database is chosen.");

        private Task<T> Read<T>(Func<SqliteConnection, T> read, CancellationToken ct) => SqliteReads.Run(Connection(), read, ct, _readLimit);
    }
}
