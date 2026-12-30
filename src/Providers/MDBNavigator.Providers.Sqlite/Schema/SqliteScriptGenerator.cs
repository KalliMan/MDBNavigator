using System.Text.Json;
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
        private readonly SqliteWorkReads? _work;
        private readonly TimeSpan? _readLimit;

        // connection: null when no file is open. The scripts that read the catalog then have nothing to read.
        // work: for the columns of virtual tables. Null when no file is open, and in tests of the rest.
        // readLimit: another one than SqliteReads' only in a test.
        public SqliteScriptGenerator(SqliteConnection? connection, SqliteWorkReads? work = null, TimeSpan? readLimit = null)
        {
            _connection = connection;
            _work = work;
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
                var (name, sql) = FindTable(connection, table);
                if (DropRefusal(connection, name, sql) is { } refusal)
                {
                    return $"-- SQLite refuses this: {InComment(refusal)}.\n{SqliteDefinitionScript.AsComment(script)}";
                }

                if (SqliteVirtualTable.Look(connection) == SqliteVirtualTable.Catalog.OddNames)
                {
                    return $"-- This can delete or change rows in other tables too: the file has two tables or views that this app can't tell apart, so it doesn't look at the foreign keys.\n"
                        + SqliteDefinitionScript.Checked(script);
                }
                var unasked = SqliteForeignKeys.TablesWithTooMany(connection);
                var touched = connection.Query<(string Table, bool IsDeleted, bool HasTriggers)>(DependentsQuery, new { Table = name, Unasked = JsonSerializer.Serialize(unasked) }).AsList();
                return Warning("deletes", "ON DELETE CASCADE", touched.Where(row => row.IsDeleted))
                    + Warning("changes", "SET NULL, SET DEFAULT or ON UPDATE CASCADE", touched.Where(row => !row.IsDeleted))
                    + (unasked.Count > 0 ? "-- More tables can be affected: the file has one with too many foreign keys to look at them.\n" : "")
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
                var name = FindTable(connection, table).Name;
                return SqliteDefinitionScript.Table(Texts(connection, name), IsMadeBySqlite(connection, name));
            }, ct);
        }

        public Task<string> GetViewDefinition(string schema, string name, CancellationToken ct = default)
        {
            InMain(schema, name);
            return Read(connection =>
            {
                var texts = Texts(connection, Find(connection, "view", name)?.Name ?? throw new DatabaseObjectNotFoundException($"View {name} was not found."));
                return SqliteDefinitionScript.View(name, texts);
            }, ct);
        }

        // For Convert to…: the view's own text, then those of its triggers.
        internal Task<List<string>> ViewTexts(string schema, string name, CancellationToken ct)
        {
            InMain(schema, name);
            return Read(connection => Texts(connection, Find(connection, "view", name)?.Name ?? throw new DatabaseObjectNotFoundException($"View {name} was not found.")), ct);
        }

        // For Convert to…: what has the name, ignoring case (a view before anything else), and whether it has triggers.
        internal Task<(string? Type, bool HasTriggers)> NameTaken(string schema, string name, CancellationToken ct)
        {
            InMain(schema, name);
            return Read(connection => connection.QuerySingle<(string?, bool)>(@"
SELECT (SELECT type FROM sqlite_schema WHERE name = @Name COLLATE NOCASE ORDER BY type <> 'view' LIMIT 1),
       EXISTS (SELECT 1 FROM sqlite_schema WHERE type = 'trigger' AND tbl_name = @Name COLLATE NOCASE);", new { Name = name }), ct);
        }

        // Every column that takes a value, each with its default: SQLite has no DEFAULT in an INSERT. NULL gives an integer primary key
        // the next number. In any other primary key (id int, integer primary key desc) SQLite keeps the NULL, in as many rows as you
        // like, so a comment asks for a value.
        public async Task<string> GetInsertTableScript(string schema, string table, CancellationToken ct = default)
        {
            var quoted = InMain(schema, table);
            // Null: a virtual table's columns, which only a SqliteWork may ask for.
            var ordinary = await Read(connection =>
            {
                var (name, sql) = FindTable(connection, table);
                return SqliteVirtualTable.NeedsWork(connection, name, sql) ? null
                    : Script(connection.Query<(string Name, string? Default, bool IsNullKey)>(ColumnsQuery, new { Table = name }).AsList(),
                        !IsReserved(name) && IsMadeBySqlite(connection, name));
            }, ct);
            return ordinary ?? Script(await (_work ?? throw new ArgumentException("No database is chosen.")).RowsAsync<(string, string?, bool)>(VirtualColumnsQuery, table,
                row => (raw.sqlite3_column_text(row, 0).utf8_to_string(), null, false), ct), false);

            string Script(List<(string Name, string? Default, bool IsNullKey)> columns, bool isInnerTable)
            {
                var script = $"INSERT INTO {quoted} ({string.Join(", ", columns.Select(column => Quote(column.Name)))})\n"
                    + $"VALUES ({string.Join(", ", columns.Select(column => SqliteDefinitionScript.Default(column.Default)))});";
                // A virtual table's inner table. sqlite_sequence and sqlite_stat1 take rows.
                if (isInnerTable)
                {
                    return "-- SQLite refuses this: only the virtual table that this table belongs to may change it.\n" + SqliteDefinitionScript.AsComment(script);
                }
                var keys = columns.Where(column => column.IsNullKey).Select(column => InComment(Quote(column.Name))).ToList();
                return (keys.Count == 0 ? "" : $"-- Put a value in: {string.Join(", ", keys)}. SQLite doesn't number this primary key, and would keep the NULL.\n")
                    + SqliteDefinitionScript.Checked(script);
            }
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
SELECT CAST(sql AS TEXT)
FROM sqlite_schema
WHERE sql IS NOT NULL AND sql <> '' AND ((type IN ('table', 'view') AND name = @Name) OR (type IN ('index', 'trigger') AND tbl_name = @Name COLLATE NOCASE))
ORDER BY type NOT IN ('table', 'view'), type, rowid;";

        // hidden 1: a virtual table's own helper columns; 2 and 3: generated columns. None of them takes a value.
        // The last column: a part of the primary key that takes NULL. Only a key that is the row's number has no index.
        private const string ColumnsQuery = @"
SELECT name, dflt_value, pk > 0 AND ""notnull"" = 0 AND dflt_value IS NULL AND EXISTS (SELECT 1 FROM temp.pragma_index_list(@Table) WHERE origin = 'pk')
FROM temp.pragma_table_xinfo(@Table)
WHERE hidden = 0
ORDER BY cid;";

        // No module of this build gives its columns a default, or a primary key without a value.
        private const string VirtualColumnsQuery = "SELECT name FROM temp.pragma_table_xinfo(?1) WHERE hidden = 0 ORDER BY cid;";

        // The tables whose rows go or change when all rows of this one are deleted, through any number of keys, without itself:
        // gone: ON DELETE CASCADE, from table to table.
        // changed: the columns that a key sets to NULL or to their default, and those that follow them by ON UPDATE. By column: most ON
        // UPDATE CASCADE keys point to an id that doesn't change here. A generated column can be computed from a changed one, so all of
        // the table's count as changed too: a table more may be named, none is left out.
        // The names are compared as SQLite does, once: then tables and columns go by number, or SQLite would hold a long name again for each key and
        // column. Only of the tables that such a key links. Without the virtual tables: they have no foreign keys, and asking one can fail or
        // compile a view (SqliteVirtualTable).
        private const string DependentsQuery = $@"
WITH RECURSIVE
tables(id, name, is_asked) AS MATERIALIZED (
    SELECT rowid, name COLLATE NOCASE, rowid NOT IN (SELECT value FROM temp.json_each(@Unasked)) FROM sqlite_schema WHERE type = 'table' AND {SqliteVirtualTable.IsOrdinarySql}),
links(child, parent) AS MATERIALIZED (
    SELECT DISTINCT t.id, p.id
    FROM (SELECT id, name FROM tables WHERE is_asked) t JOIN temp.pragma_foreign_key_list(t.name) f JOIN tables p ON p.name = f.""table""
    WHERE f.on_delete IN ('CASCADE', 'SET NULL', 'SET DEFAULT') OR f.on_update IN ('CASCADE', 'SET NULL', 'SET DEFAULT')),
columns(tab, id, name, pk, is_generated) AS MATERIALIZED (
    SELECT t.id, c.cid, c.name COLLATE NOCASE, c.pk, c.hidden IN (2, 3)
    FROM (SELECT child AS id FROM links UNION SELECT parent FROM links) l JOIN tables t ON t.id = l.id JOIN temp.pragma_table_xinfo(t.name) c),
keys(child, id, seq, col, parent, target, on_delete, on_update) AS MATERIALIZED (
    SELECT t.id, f.id, f.seq, c.id, p.id, coalesce(named.id, first.id), f.on_delete, f.on_update
    FROM (SELECT id, name FROM tables WHERE is_asked) t JOIN temp.pragma_foreign_key_list(t.name) f JOIN tables p ON p.name = f.""table""
    LEFT JOIN columns c ON c.tab = t.id AND c.name = f.""from""
    LEFT JOIN columns named ON named.tab = p.id AND named.name = f.""to""
    LEFT JOIN columns first ON f.""to"" IS NULL AND first.tab = p.id AND first.pk = f.seq + 1
    WHERE f.on_delete IN ('CASCADE', 'SET NULL', 'SET DEFAULT') OR f.on_update IN ('CASCADE', 'SET NULL', 'SET DEFAULT')),
gone(tab) AS (
    SELECT id FROM tables WHERE name = @Table
    UNION
    SELECT k.child FROM gone JOIN keys k ON k.parent = gone.tab WHERE k.on_delete = 'CASCADE'),
changed(tab, col) AS (
    SELECT k.child, k.col FROM gone JOIN keys k ON k.parent = gone.tab WHERE k.on_delete IN ('SET NULL', 'SET DEFAULT')
    UNION
    SELECT k.child, k.col
    FROM changed JOIN keys f ON f.parent = changed.tab AND f.target = changed.col AND f.on_update IN ('CASCADE', 'SET NULL', 'SET DEFAULT')
    JOIN keys k ON k.child = f.child AND k.id = f.id AND (k.seq = f.seq OR f.on_update <> 'CASCADE')
    UNION
    SELECT changed.tab, c.id FROM changed JOIN columns c ON c.tab = changed.tab WHERE c.is_generated),
touched(tab, is_deleted) AS (SELECT tab, 1 FROM gone UNION SELECT tab, 0 FROM changed)
SELECT t.name, touched.is_deleted, t.name IN (SELECT tbl_name FROM sqlite_schema WHERE type = 'trigger')
FROM touched JOIN tables t ON t.id = touched.tab
WHERE t.name <> @Table
ORDER BY t.name, t.name COLLATE BINARY;";

        private static List<string> Texts(SqliteConnection connection, string name)
            => connection.Query<string>(TextsQuery, new { Name = name }).AsList();

        // Every table and view has a text. A damaged or crafted file can list something else as one, and that isn't found.
        private static (string Name, string Sql)? Find(SqliteConnection connection, string type, string name)
            => connection.QueryFirstOrDefault<(string, string)?>("SELECT name, CAST(sql AS TEXT) FROM sqlite_schema WHERE type = @Type AND name = @Name AND sql IS NOT NULL AND sql <> '';", new { Type = type, Name = name });

        private static (string Name, string Sql) FindTable(SqliteConnection connection, string table)
            => Find(connection, "table", table) ?? throw new DatabaseObjectNotFoundException($"Table {table} was not found.");

        // Names that nobody else can give: "object name reserved for internal use".
        private static bool IsReserved(string name) => name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase);

        // Also the tables in which a virtual table keeps its data.
        private static bool IsMadeBySqlite(SqliteConnection connection, string table) => IsReserved(table) || SqliteVirtualTable.IsInnerTable(connection, table);

        // What SQLite has against dropping the table, in its words, or null. From the names, without asking SQLite: preparing a DROP compiles the
        // DELETE of the table's rows with every key, trigger and view that hangs on it, the DELETE of its statistics, and starts a virtual table's module.
        // A small file can make that take gigabytes and minutes, and nothing ends it.
        private static string? DropRefusal(SqliteConnection connection, string table, string sql)
        {
            // The statistics may be dropped.
            var isKept = IsReserved(table) && !table.StartsWith("sqlite_stat", StringComparison.OrdinalIgnoreCase);
            if (isKept || SqliteVirtualTable.IsInnerTable(connection, table))
            {
                return $"table {table} may not be dropped";
            }
            return !SqliteVirtualTable.IsOrdinary(sql) && SqliteVirtualTable.ModuleOf(table, sql) is { } module
                && !connection.ExecuteScalar<bool>("SELECT EXISTS (SELECT 1 FROM temp.pragma_module_list WHERE name = @Module COLLATE NOCASE);", new { Module = module })
                ? $"no such module: {module}" : null;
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
