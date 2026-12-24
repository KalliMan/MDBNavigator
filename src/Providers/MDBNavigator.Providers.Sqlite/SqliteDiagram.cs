using MDBNavigator.Providers.Abstractions.Schema;

namespace MDBNavigator.Providers.Sqlite
{
    internal sealed class SqliteDiagramTableRow
    {
        public string Name { get; init; } = "";
        // The CREATE text. SQLite begins it with CREATE TABLE or CREATE VIRTUAL TABLE itself, whatever the user typed.
        public string Sql { get; init; } = "";
    }

    // One row per column, a table's rows together, in the diagram's order.
    internal sealed class SqliteDiagramColumnRow
    {
        public string TableName { get; init; } = "";
        public string Name { get; init; } = "";
        public string DataType { get; init; } = "";
        public bool IsNullable { get; init; }
        public bool IsPrimaryKey { get; init; }
    }

    // One row per column of a foreign key, in the key's order; a table's keys in the order they were declared.
    internal sealed class SqliteDiagramKeyRow
    {
        public string TableName { get; init; } = "";
        // SQLite's number of the key in its table: the last one declared has 0.
        public long Id { get; init; }
        public string ColumnName { get; init; } = "";
        // The key names no columns of the other table (REFERENCES customer), which means that table's primary key.
        public bool ToPrimaryKey { get; init; }
        // Spelled as the other table itself has them. Null for a table that isn't among the diagram's, or a column it doesn't have.
        public string? ToTable { get; init; }
        public string? ToColumn { get; init; }
    }

    // Makes the ER diagram from its catalog rows (SqliteSchemaReader.GetDiagram). Pure, so the limits have unit tests.
    internal static class SqliteDiagram
    {
        // The limits of the other server types' diagrams.
        internal const int MaxTables = 200;
        internal const int MaxColumnRows = 20_000;

        // What SQLite's own modules call the tables they keep a virtual table's data in: its name, "_" and one of these.
        // For the modules of this build: full-text search (fts3, fts4, fts5) and R-tree with geopoly. Another module's are drawn like
        // any table.
        private static readonly string[] InnerTableEndings =
            ["content", "segments", "segdir", "docsize", "stat", "data", "idx", "config", "node", "parent", "rowid"];

        // The first MaxTables + 1 tables that are drawn; the extra one says that there are more. Virtual tables and the tables that
        // they keep their data in are left out: they can't have foreign keys, and SQLite reads a virtual table's columns by starting
        // its module, which fails when this build doesn't have it. One such table would leave the whole file without a diagram.
        // DistinctBy: names that aren't valid UTF-8 can be different in the file and the same here.
        internal static IReadOnlyList<SqliteDiagramTableRow> Choose(IEnumerable<SqliteDiagramTableRow> tableRows)
        {
            var all = tableRows.DistinctBy(table => table.Name, StringComparer.Ordinal).ToList();
            var virtualTables = all.Where(IsVirtual).ToList();
            var inner = virtualTables.SelectMany(table => InnerTableEndings.Select(ending => $"{table.Name}_{ending}"))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return all.Where(table => !IsVirtual(table) && !inner.Contains(table.Name)).Take(MaxTables + 1).ToList();
        }

        private static bool IsVirtual(SqliteDiagramTableRow table) => table.Sql.StartsWith("CREATE VIRTUAL TABLE", StringComparison.OrdinalIgnoreCase);

        // The tables that are drawn, and whether some were left out. columnRows: of the chosen tables, up to MaxColumnRows + 1; the extra
        // row says that there are more.
        internal static (IReadOnlyList<DiagramTable> Tables, bool Truncated) Tables(IReadOnlyList<SqliteDiagramColumnRow> columnRows)
        {
            // From the column rows, not from the chosen names: every table has a column, so one without rows was dropped by another
            // program between the two reads, or its name isn't valid UTF-8 and nothing can ask for it.
            var tables = columnRows.GroupBy(row => row.TableName, StringComparer.Ordinal)
                .Select(table => new DiagramTable
                {
                    Schema = SqliteSchemaReader.MainSchema,
                    Name = table.Key,
                    Columns = table.Select(row => new DiagramColumn
                    {
                        Name = row.Name,
                        DataType = row.DataType,
                        IsNullable = row.IsNullable,
                        IsPrimaryKey = row.IsPrimaryKey
                    }).ToList()
                })
                .ToList();

            var truncated = false;
            if (columnRows.Count > MaxColumnRows)
            {
                // The extra row proves the last table may be cut short: drop it whole.
                tables.RemoveAt(tables.Count - 1);
                truncated = true;
            }
            if (tables.Count > MaxTables)
            {
                tables.RemoveRange(MaxTables, tables.Count - MaxTables);
                truncated = true;
            }

            return (tables, truncated);
        }

        // tables: from Tables. chosen: from Choose, for the CREATE texts. keyRows: of these tables.
        internal static IReadOnlyList<DiagramForeignKey> ForeignKeys(IReadOnlyList<DiagramTable> tables, IReadOnlyList<SqliteDiagramTableRow> chosen,
            IEnumerable<SqliteDiagramKeyRow> keyRows)
        {
            var kept = tables.ToDictionary(table => table.Name, StringComparer.Ordinal);
            var sqlOf = chosen.ToDictionary(table => table.Name, table => table.Sql, StringComparer.Ordinal);
            var foreignKeys = new List<DiagramForeignKey>();
            foreach (var table in keyRows.GroupBy(row => row.TableName, StringComparer.Ordinal))
            {
                var keys = table.GroupBy(row => row.Id).ToList();
                // SQLite tells no names, but the CREATE text has them, in the same order. Should the two ever not match, no name is
                // better than another key's.
                var names = SqliteTableConstraints.ForeignKeyNames(sqlOf[table.Key]);
                for (var i = 0; i < keys.Count; i++)
                {
                    var key = keys[i].ToList();
                    // SQLite takes a key to anything. Left out: one to a table that isn't drawn or doesn't exist, to a column that
                    // doesn't exist, and to the primary key of a table that has none or one of another number of columns.
                    if (key[0].ToTable is not { } toName || !kept.TryGetValue(toName, out var to) || key.Any(row => row.ToColumn is null)
                        || (key[0].ToPrimaryKey && to.Columns.Count(column => column.IsPrimaryKey) != key.Count))
                    {
                        continue;
                    }
                    foreignKeys.Add(new DiagramForeignKey
                    {
                        Name = names.Count == keys.Count ? names[i] ?? "" : "",
                        FromSchema = SqliteSchemaReader.MainSchema,
                        FromTable = table.Key,
                        FromColumns = key.Select(row => row.ColumnName).ToList(),
                        ToSchema = SqliteSchemaReader.MainSchema,
                        ToTable = to.Name,
                        ToColumns = key.Select(row => row.ToColumn!).ToList()
                    });
                }
            }
            return foreignKeys;
        }
    }
}
