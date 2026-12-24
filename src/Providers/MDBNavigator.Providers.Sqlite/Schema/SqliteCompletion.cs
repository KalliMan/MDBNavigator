using Dapper;
using MDBNavigator.Providers.Abstractions.Schema;
using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text.Json;

namespace MDBNavigator.Providers.Sqlite
{
    // The names for autocomplete and the assistant. The file's own tables come from two reads, whatever their number. The columns of views and
    // virtual tables are SqliteViewColumns' work, and whatever happens there, the list has the tables.
    internal static class SqliteCompletion
    {
        // The other server types' limit, for the tables and views too.
        internal const int MaxColumns = 50_000;

        // A longer name is left out, and a longer type: nobody types those, and all of them go into the assistant's prompt.
        internal const int MaxText = 128;

        // The texts of all virtual tables together. The others have no columns in the list.
        private const int MaxVirtualTexts = 10_000_000;

        // Objects: the tables and views to list. TableNames: every table's, those that aren't listed too, because a view can read them.
        // Columns: of the ordinary ones. Virtual: those that may be asked. HasOwnTables: the names that begin with sqlite_ are only SQLite's own
        // small tables. HasMore: columns are left to read (SqliteViewColumns).
        internal sealed record Tables(IReadOnlyList<(string Name, string Kind)> Objects, IReadOnlyList<string> TableNames,
            IReadOnlyDictionary<string, List<CompletionColumn>> Columns, IReadOnlyList<string> Virtual, bool HasOwnTables, bool HasMore, bool IsCut);

        // Runs in SqliteReads.
        internal static Tables ReadTables(SqliteConnection connection)
        {
            // DistinctBy: names that aren't valid UTF-8 can be different in the file and the same here.
            var rows = connection.Query<ObjectRow>(ObjectsQuery, new { Rows = MaxColumns + 1 }).DistinctBy(row => row.Name, StringComparer.Ordinal).ToList();
            var tables = rows.Where(row => row.Type == "table").ToList();
            var inner = SqliteVirtualTable.InnerTables(tables.Where(row => !SqliteVirtualTable.IsOrdinary(row.Sql)).Select(row => row.Name));

            var catalog = SqliteVirtualTable.Look(connection);
            var ordinary = catalog == SqliteVirtualTable.Catalog.OddNames ? []
                : tables.Where(row => SqliteVirtualTable.IsOrdinary(row.Sql) && SqliteVirtualTable.IsReadable(row.Name)).Select(row => row.Name).ToList();
            var columns = connection.Query<ColumnRow>(ColumnsQuery, new { Tables = JsonSerializer.Serialize(ordinary), Rows = MaxColumns + 1 }).ToList();
            // Without all names nobody can tell what a view reads.
            var isWhole = rows.Count <= MaxColumns;
            var mayAsk = isWhole && catalog == SqliteVirtualTable.Catalog.Clean;
            var virtualTables = mayAsk && ordinary.Count < tables.Count ? Virtual(connection) : [];

            return new Tables(
                rows.Take(MaxColumns).Where(row => !inner.Contains(row.Name)).Select(row => (row.Name, row.Type)).ToList(),
                tables.Select(row => row.Name).ToList(),
                columns.Take(MaxColumns).GroupBy(row => row.TableAt).ToDictionary(table => ordinary[table.Key],
                    table => table.Select(row => new CompletionColumn { Name = row.Name, DataType = row.DataType }).ToList(), StringComparer.Ordinal),
                virtualTables, connection.ExecuteScalar<bool>(HasOwnTablesQuery), mayAsk && (virtualTables.Count > 0 || rows.Count > tables.Count),
                !isWhole || columns.Count > MaxColumns);
        }

        // The virtual tables that are worth asking for their columns.
        private static List<string> Virtual(SqliteConnection connection)
        {
            var names = SqliteVirtualTable.ReadNames(connection);
            var found = new List<string>();
            var left = MaxVirtualTexts;
            foreach (var (name, sql) in connection.Query<(string Name, string Sql)>(VirtualQuery, new { SqliteVirtualTable.MaxText }, buffered: false))
            {
                left -= sql.Length;
                if (left < 0)
                {
                    break;
                }
                if (SqliteVirtualTable.IsWorthAsking(name, sql, names))
                {
                    found.Add(name);
                }
            }
            return found;
        }

        // more: the columns that SqliteViewColumns found.
        // isCut: some columns didn't fit the limit. isForNow: a later try may find more.
        internal static CompletionSchema Schema(Tables tables, IReadOnlyDictionary<string, List<CompletionColumn>> more, bool isCut = false, bool isForNow = false) => new()
        {
            SearchPath = [SqliteSchemaReader.MainSchema],
            Schemas = [SqliteSchemaReader.MainSchema],
            Relations = tables.Objects.Where(found => IsPlain(found.Name)).Select(found => Relation(found.Name, found.Kind,
                tables.Columns.GetValueOrDefault(found.Name) ?? more.GetValueOrDefault(found.Name))).ToList(),
            // SQLite has none of the user's. Its own are in the UI (sqliteWords.ts), which knows them without a file.
            Functions = [],
            CaseSensitive = false,
            Truncated = tables.IsCut || isCut,
            ColumnsMissingForNow = isForNow
        };

        // columns: null when nobody could or may ask for them. Every table and view has at least one.
        private static CompletionRelation Relation(string name, string kind, List<CompletionColumn>? columns) => new()
        {
            Schema = SqliteSchemaReader.MainSchema,
            Name = name,
            Kind = kind,
            ColumnsUnknown = columns is null,
            Columns = (columns ?? []).Where(column => IsPlain(column.Name)).Select(column => new CompletionColumn
            {
                Name = column.Name,
                DataType = Type(column.DataType),
                NotForAssistant = kind == "view" ? !IsName(column.Name) : column.Name.AsSpan().IndexOfAny('\'', '"', '`') >= 0
            }).ToList()
        };

        // Short, and on one line. The file is somebody else's, and a name with line breaks could look like a part of the prompt.
        private static bool IsPlain(string text) => text.Length <= MaxText && !text.Any(c => char.IsControl(c)
            || char.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

        // A view's column without a name of its own is called by its expression, with the texts in it: coalesce(x, 'bob owes 500'). So only what
        // looks like a name goes to the assistant: words that begin with a letter or _, with nothing else in them than letters, digits, _ and $. A
        // table made from a query has such columns too, but its other names are the user's own, so only those with a quote stay here.
        private static bool IsName(string text) => text.Split(' ').All(word => word.Length > 0 && (char.IsLetter(word[0]) || word[0] == '_')
            && word.All(c => char.IsLetterOrDigit(c) || c is '_' or '$'));

        // A type can be declared over several lines, decimal(10,\n2).
        private static string Type(string declared)
        {
            var type = declared.Length > MaxText ? "" : string.Join(' ', declared.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return IsPlain(type) ? type : "";
        }

        // In the tree's order, without SQLite's own tables. Of a table's text only what tells a virtual one. CAST: a changed file can have a blob there.
        private const string ObjectsQuery = @"
SELECT type AS Type, CAST(name AS TEXT) AS Name, coalesce(substr(CAST(sql AS TEXT), 1, 20), '') AS Sql
FROM sqlite_schema
WHERE type IN ('table', 'view') AND name NOT LIKE 'sqlite\_%' ESCAPE '\'
ORDER BY name COLLATE NOCASE, name
LIMIT @Rows;";

        private const string VirtualQuery = $@"
SELECT name, CAST(sql AS TEXT)
FROM sqlite_schema
WHERE type = 'table' AND name NOT LIKE 'sqlite\_%' ESCAPE '\' AND NOT {SqliteVirtualTable.IsOrdinarySql} AND length(sql) <= @MaxText
ORDER BY name COLLATE NOCASE, name;";

        // Nobody but SQLite can make a table with such a name, but a changed file can have one, or a view.
        private const string HasOwnTablesQuery = @"
SELECT NOT EXISTS (
    SELECT 1 FROM sqlite_schema
    WHERE type IN ('table', 'view') AND name LIKE 'sqlite\_%' ESCAPE '\'
        AND (coalesce(sql, '') NOT LIKE 'CREATE TABLE sqlite\_%' ESCAPE '\' OR length(sql) > 200));";

        // The type as declared, empty where none is. The table's place in the list and not its name: SQLite would hold a long name once for each
        // column, 2 GB for one of a million characters.
        private const string ColumnsQuery = @"
SELECT t.key AS TableAt, c.name AS Name, c.type AS DataType
FROM temp.json_each(@Tables) AS t
JOIN temp.pragma_table_xinfo(t.value) AS c
WHERE c.hidden <> 1
ORDER BY t.key, c.cid
LIMIT @Rows;";

        private sealed class ObjectRow
        {
            public string Type { get; init; } = "";
            public string Name { get; init; } = "";
            public string Sql { get; init; } = "";
        }

        private sealed class ColumnRow
        {
            public int TableAt { get; init; }
            public string Name { get; init; } = "";
            public string DataType { get; init; } = "";
        }
    }
}
