using MDBNavigator.Providers.Abstractions.Schema;

namespace MDBNavigator.Providers.MySql
{
    // The open database (null without one) and the server's lower_case_table_names.
    internal sealed class MySqlDiagramDatabaseRow
    {
        public string? Name { get; init; }
        public long LowerCaseNames { get; init; }
    }

    // One row per column of the diagram's tables, ordered by table. TableName is spelled as information_schema.TABLES has it.
    internal sealed class MySqlDiagramColumnRow
    {
        public string TableName { get; init; } = "";
        public string Name { get; init; } = "";
        public string DataType { get; init; } = "";
        public bool IsNullable { get; init; }
    }

    // One row per column of a table's primary key (ToTable null) or of one of its foreign keys, in the key's order.
    internal sealed class MySqlDiagramKeyRow
    {
        public string TableName { get; init; } = "";
        public string Name { get; init; } = "";
        public string ColumnName { get; init; } = "";
        public string? ToSchema { get; init; }
        public string? ToTable { get; init; }
        public string? ToColumn { get; init; }
    }

    // Makes the ER diagram from its catalog rows (MySqlSchemaReader.GetDiagram). Pure, so the limits and the name rules have unit
    // tests without a server.
    internal static class MySqlDiagram
    {
        // The caps of PostgreSQL's and SQL Server's diagrams.
        internal const int MaxTables = 200;
        internal const int MaxColumnRows = 20_000;

        // tableNames: up to MaxTables + 1 tables in the diagram's order; the extra one says that there are more. columnRows: up to
        // MaxColumnRows + 1 rows of those tables in the same order, a table's rows together; the extra row says that there are
        // more. A table can have no rows: the user may see it but none of its columns (MySQL: a right such as TRIGGER on the table
        // alone). It is drawn without columns, as the tree lists it, and it counts towards the limits, as SQL Server's edge table
        // without columns does. database: DATABASE(), the schema of every table. lowerCaseNames: 0 when the server compares table
        // and database names exactly, as on Linux; otherwise it keeps or compares them in lower case, and so does this.
        internal static DatabaseDiagram Build(string database, long lowerCaseNames, IReadOnlyList<string> tableNames,
            IReadOnlyList<MySqlDiagramColumnRow> columnRows, IEnumerable<MySqlDiagramKeyRow> keyRows)
        {
            var keys = keyRows.ToList();
            var primaryKey = keys.Where(row => row.ToTable is null).Select(row => (row.TableName, row.ColumnName)).ToHashSet();

            // Exact names: both come from the same rows of information_schema.TABLES, and with lower_case_table_names 0 a database
            // can have film and Film.
            var columnsOf = columnRows.GroupBy(row => row.TableName, StringComparer.Ordinal)
                .ToDictionary(table => table.Key, table => table.ToList(), StringComparer.Ordinal);
            var names = tableNames.ToList();

            var truncated = false;
            if (columnRows.Count > MaxColumnRows)
            {
                // The rows stop in the last row's table, which may be cut short: it is left out whole, and so are the tables after
                // it, which got no rows because of the limit, not because they have no columns. (-1 only if a table came between
                // the two reads.)
                var cut = names.IndexOf(columnRows[^1].TableName);
                if (cut >= 0)
                {
                    names.RemoveRange(cut, names.Count - cut);
                }
                truncated = true;
            }
            if (names.Count > MaxTables)
            {
                names.RemoveRange(MaxTables, names.Count - MaxTables);
                truncated = true;
            }

            var tables = names
                .Select(name => new DiagramTable
                {
                    Schema = database,
                    Name = name,
                    Columns = (columnsOf.GetValueOrDefault(name) ?? []).Select(row => new DiagramColumn
                    {
                        Name = row.Name,
                        DataType = row.DataType,
                        IsNullable = row.IsNullable,
                        IsPrimaryKey = primaryKey.Contains((name, row.Name))
                    }).ToList()
                })
                .ToList();

            // Where a key points is the server's own spelling, compared as the server compares it.
            var comparer = lowerCaseNames == 0 ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
            var kept = new Dictionary<string, DiagramTable>(comparer);
            foreach (var table in tables)
            {
                kept.TryAdd(table.Name, table);
            }

            var foreignKeys = new List<DiagramForeignKey>();
            foreach (var key in keys.Where(row => row.ToTable is not null).GroupBy(row => (row.TableName, row.Name)))
            {
                var first = key.First();
                // Left out: a key to another database, to a table that isn't drawn or doesn't exist (one made with
                // foreign_key_checks off), and one with a column that isn't drawn: the user may not see it. MySQL then lists the
                // columns of the key the user may see, MariaDB nothing of it; what MySQL lists is drawn, as the app can't tell it
                // from a whole key.
                if (!comparer.Equals(first.ToSchema, database)
                    || !kept.TryGetValue(first.TableName, out var from) || !kept.TryGetValue(first.ToTable!, out var to)
                    || !key.All(row => ColumnOf(from, row.ColumnName) is not null && ColumnOf(to, row.ToColumn) is not null))
                {
                    continue;
                }
                foreignKeys.Add(new DiagramForeignKey
                {
                    Name = first.Name,
                    FromSchema = database,
                    FromTable = from.Name,
                    FromColumns = key.Select(row => ColumnOf(from, row.ColumnName)!).ToList(),
                    ToSchema = database,
                    ToTable = to.Name,
                    ToColumns = key.Select(row => ColumnOf(to, row.ToColumn)!).ToList()
                });
            }

            return new DatabaseDiagram { Tables = tables, ForeignKeys = foreignKeys, Truncated = truncated };
        }

        // The drawn column's own spelling, which the UI finds the line's ends by. Without case, as both servers compare column
        // names: a key keeps the spelling it was written with when its table was made later (foreign_key_checks off) or made
        // again, and two columns of one table can't differ only in case. Ordinal, so an accent still counts.
        private static string? ColumnOf(DiagramTable table, string? name)
            => table.Columns.FirstOrDefault(column => string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase))?.Name;
    }
}
