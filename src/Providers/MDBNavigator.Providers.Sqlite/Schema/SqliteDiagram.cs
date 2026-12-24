using MDBNavigator.Providers.Abstractions.Schema;

namespace MDBNavigator.Providers.Sqlite
{
    internal sealed class SqliteDiagramTableRow
    {
        public string Name { get; init; } = "";
        // The CREATE text, see SqliteVirtualTable.IsOrdinary.
        public string Sql { get; init; } = "";
    }

    // One row per column, a table's rows together, in the diagram's order.
    internal sealed class SqliteDiagramColumnRow
    {
        // The table's place among the chosen ones.
        public int TableAt { get; init; }
        public string Name { get; init; } = "";
        public string DataType { get; init; } = "";
        public bool IsNullable { get; init; }
        public bool IsPrimaryKey { get; init; }
    }

    // One row per column of a foreign key, in the key's order; a table's keys in the order they were declared.
    internal sealed class SqliteDiagramKeyRow
    {
        // The places of the table among the drawn ones and of the column in it. No names: a file can have 20,000 keys at one column with a long one.
        public int TableAt { get; init; }
        // SQLite's number of the key in its table: the last one declared has 0.
        public long Id { get; init; }
        public long? ColumnAt { get; init; }
        // The key names no columns of the other table (REFERENCES customer), which means that table's primary key.
        public bool ToPrimaryKey { get; init; }
        // Null for a table that isn't among the diagram's, or a column it doesn't have.
        public long? ToTableAt { get; init; }
        public long? ToColumnAt { get; init; }
    }

    // Makes the ER diagram from its catalog rows (SqliteSchemaReader.GetDiagram). Pure, so the limits have unit tests.
    internal static class SqliteDiagram
    {
        // The limits of the other server types' diagrams.
        internal const int MaxTables = 200;
        internal const int MaxColumnRows = 20_000;

        // Of all names in the keys together. In an ordinary file 20,000 keys have about a million.
        internal const int MaxKeyChars = 10_000_000;

        // The first MaxTables + 1 tables that are drawn; the extra one says that there are more. Virtual tables and the tables that
        // they keep their data in are left out: they can't have foreign keys, and SQLite reads a virtual table's columns by starting
        // its module, which fails when this build doesn't have it. One such table would leave the whole file without a diagram.
        // DistinctBy: names that aren't valid UTF-8 can be different in the file and the same here.
        internal static IReadOnlyList<SqliteDiagramTableRow> Choose(IEnumerable<SqliteDiagramTableRow> tableRows)
        {
            var all = tableRows.DistinctBy(table => table.Name, StringComparer.Ordinal).ToList();
            var inner = SqliteVirtualTable.InnerTables(all.Where(table => !SqliteVirtualTable.IsOrdinary(table.Sql)).Select(table => table.Name));
            return all.Where(table => SqliteVirtualTable.IsOrdinary(table.Sql) && SqliteVirtualTable.IsReadable(table.Name) && !inner.Contains(table.Name)).Take(MaxTables + 1).ToList();
        }

        // The tables that are drawn, and whether some were left out. columnRows: of the chosen tables, up to MaxColumnRows + 1; the extra
        // row says that there are more.
        internal static (IReadOnlyList<DiagramTable> Tables, bool Truncated) Tables(IReadOnlyList<SqliteDiagramTableRow> chosen, IReadOnlyList<SqliteDiagramColumnRow> columnRows)
        {
            // From the column rows, not from the chosen names: every table has a column, so one without rows was dropped by another
            // program between the two reads, or its name isn't valid UTF-8 and nothing can ask for it.
            var tables = columnRows.GroupBy(row => row.TableAt)
                .Select(table => new DiagramTable
                {
                    Schema = SqliteSchemaReader.MainSchema,
                    Name = chosen[table.Key].Name,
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

        // tables: from Tables. chosen: from Choose, for the CREATE texts. keyRows: of these tables. Truncated: keys were left out by MaxKeyChars,
        // because the answer has the names again in each key.
        internal static (IReadOnlyList<DiagramForeignKey> Keys, bool Truncated) ForeignKeys(IReadOnlyList<DiagramTable> tables, IReadOnlyList<SqliteDiagramTableRow> chosen,
            IEnumerable<SqliteDiagramKeyRow> keyRows)
        {
            var sqlOf = chosen.ToDictionary(table => table.Name, table => table.Sql, StringComparer.Ordinal);
            var foreignKeys = new List<DiagramForeignKey>();
            var chars = 0L;
            foreach (var table in keyRows.GroupBy(row => row.TableAt))
            {
                var from = tables[table.Key];
                var keys = table.GroupBy(row => row.Id).ToList();
                // SQLite tells no names, but the CREATE text has them, in the same order. Should the two ever not match, no name is
                // better than another key's.
                var names = SqliteTableConstraints.ForeignKeyNames(sqlOf[from.Name]);
                for (var i = 0; i < keys.Count; i++)
                {
                    var key = keys[i].ToList();
                    // SQLite takes a key to anything. Left out: one to a table that isn't drawn or doesn't exist, to a column that
                    // doesn't exist, and to the primary key of a table that has none or one of another number of columns.
                    if (key[0].ToTableAt is not { } toAt || key.Any(row => row.ColumnAt is null || row.ToColumnAt is null)
                        || (key[0].ToPrimaryKey && tables[(int)toAt].Columns.Count(column => column.IsPrimaryKey) != key.Count))
                    {
                        continue;
                    }
                    var to = tables[(int)toAt];
                    var foreignKey = new DiagramForeignKey
                    {
                        Name = names.Count == keys.Count ? names[i] ?? "" : "",
                        FromSchema = SqliteSchemaReader.MainSchema,
                        FromTable = from.Name,
                        FromColumns = key.Select(row => from.Columns[(int)row.ColumnAt!].Name).ToList(),
                        ToSchema = SqliteSchemaReader.MainSchema,
                        ToTable = to.Name,
                        ToColumns = key.Select(row => to.Columns[(int)row.ToColumnAt!].Name).ToList()
                    };
                    chars += foreignKey.Name.Length + foreignKey.FromTable.Length + foreignKey.ToTable.Length
                        + foreignKey.FromColumns.Sum(name => name.Length) + foreignKey.ToColumns.Sum(name => name.Length);
                    if (chars > MaxKeyChars)
                    {
                        return (foreignKeys, true);
                    }
                    foreignKeys.Add(foreignKey);
                }
            }
            return (foreignKeys, false);
        }
    }
}
