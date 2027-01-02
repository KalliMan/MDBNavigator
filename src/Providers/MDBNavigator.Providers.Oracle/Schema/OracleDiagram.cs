using MDBNavigator.Providers.Abstractions.Schema;

namespace MDBNavigator.Providers.Oracle
{
    // One row per column of a primary key ('P'), a unique ('U') or a foreign key ('R'), in the key's order. Target is what a foreign key
    // points to: the name of a primary or unique key, not of a table.
    internal sealed class OracleDiagramKeyRow
    {
        public string TableName { get; init; } = "";
        public string Name { get; init; } = "";
        public string Type { get; init; } = "";
        public string? TargetOwner { get; init; }
        public string? TargetName { get; init; }
        public string ColumnName { get; init; } = "";
    }

    // Makes the ER diagram from its catalog rows (OracleSchemaReader.GetDiagram). Pure, so the limits have unit tests without a server.
    internal static class OracleDiagram
    {
        // The caps of the other servers' diagrams.
        internal const int MaxTables = 200;
        internal const int MaxColumnRows = 20_000;

        // tableNames: up to MaxTables + 1, by name; the extra one says that there are more. columnRows: up to MaxColumnRows + 1 of those
        // tables in the same order; the extra row says the same. Names are compared exactly: FILM and "Film" are two tables.
        internal static DatabaseDiagram Build(string schema, IReadOnlyList<string> tableNames, IReadOnlyList<OracleColumnRow> columnRows,
            IReadOnlyList<OracleDiagramKeyRow> keyRows)
        {
            var names = tableNames.ToList();
            var truncated = false;
            if (columnRows.Count > MaxColumnRows)
            {
                // The rows stop in the last row's table, which may be cut short: it is left out whole, and so are the tables after it, which
                // got no rows. (-1 only if the table came between the two reads.)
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

            var columnsOf = columnRows.ToLookup(row => row.TableName, StringComparer.Ordinal);
            // A schema has each constraint's name once.
            var keys = keyRows.GroupBy(row => row.Name, StringComparer.Ordinal).ToDictionary(key => key.Key, key => key.ToList(), StringComparer.Ordinal);
            var primaryKey = keyRows.Where(row => row.Type == "P").Select(row => (row.TableName, row.ColumnName)).ToHashSet();

            var tables = names
                .Select(name => new DiagramTable
                {
                    Schema = schema,
                    Name = name,
                    Columns = columnsOf[name].Select(row => new DiagramColumn
                    {
                        Name = row.ColumnName,
                        DataType = OracleTypeText.Of(row),
                        IsNullable = row.Nullable == "Y",
                        IsPrimaryKey = primaryKey.Contains((name, row.ColumnName))
                    }).ToList()
                })
                .ToList();

            // A line needs both its ends. Left out: a key to another schema, to a table that isn't drawn or that the user may not see, and one
            // on an attribute of an object column ("HOME"."STREET"), which is no column of its own.
            var drawn = tables.SelectMany(table => table.Columns.Select(column => (table.Name, column.Name))).ToHashSet();
            var foreignKeys = new List<DiagramForeignKey>();
            foreach (var key in keys.Values.Where(key => key[0].Type == "R" && key[0].TargetOwner == schema))
            {
                if (!keys.TryGetValue(key[0].TargetName ?? "", out var target) || !key.Concat(target).All(row => drawn.Contains((row.TableName, row.ColumnName))))
                {
                    continue;
                }
                foreignKeys.Add(new DiagramForeignKey
                {
                    Name = key[0].Name,
                    FromSchema = schema,
                    FromTable = key[0].TableName,
                    FromColumns = key.Select(row => row.ColumnName).ToList(),
                    ToSchema = schema,
                    ToTable = target[0].TableName,
                    ToColumns = target.Select(row => row.ColumnName).ToList()
                });
            }

            return new DatabaseDiagram { Tables = tables, ForeignKeys = foreignKeys, Truncated = truncated };
        }
    }
}
