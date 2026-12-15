using MDBNavigator.Providers.Abstractions.Schema;

namespace MDBNavigator.Providers.SqlServer
{
    // One row per column of the diagram's tables, ordered by table. A table without columns still has one row (ColumnName is
    // null): an edge table can have only the columns SQL Server adds itself, which are left out.
    internal sealed class SqlServerDiagramColumnRow : SqlServerTypedColumn
    {
        public string Schema { get; init; } = "";
        public string Table { get; init; } = "";
        public string? ColumnName { get; init; }
        public bool IsNullable { get; init; }
        public bool IsPrimaryKey { get; init; }
    }

    // One row per column pair of a foreign key, in the key's order. Not the names joined into one text, as PostgreSQL's
    // are: a name may hold any character here, the separator too, and STRING_AGG fails above 8,000 bytes.
    internal sealed class SqlServerDiagramKeyRow
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string FromSchema { get; init; } = "";
        public string FromTable { get; init; } = "";
        public string FromColumn { get; init; } = "";
        public string ToSchema { get; init; } = "";
        public string ToTable { get; init; } = "";
        public string ToColumn { get; init; } = "";
    }

    // Makes the ER diagram from its catalog rows (SqlServerSchemaReader.GetDiagram). Pure, so the limits have unit tests.
    internal static class SqlServerDiagram
    {
        // The caps of PostgreSQL's diagram (PostgresSchemaReader).
        internal const int MaxTables = 200;
        internal const int MaxColumnRows = 20_000;

        // columnRows: up to MaxColumnRows + 1; the extra row says that there are more. Their order is the diagram's: the
        // query puts the temporal history tables last and keeps a table's columns together, so the limits below cut the
        // history tables first and then the last table. GroupBy keeps the first appearance of each table, so this never
        // sorts the tables itself: by name, an unnamed history table (MSSQL_TemporalHistoryFor_<id>) would be kept before
        // real ones.
        internal static DatabaseDiagram Build(IReadOnlyCollection<SqlServerDiagramColumnRow> columnRows, IEnumerable<SqlServerDiagramKeyRow> keyRows)
        {
            // Names are compared exactly: they come from the same catalog rows, and a case-sensitive database can have
            // both Film and film.
            var tables = columnRows.GroupBy(row => (row.Schema, row.Table))
                .Select(table => new DiagramTable
                {
                    Schema = table.Key.Schema,
                    Name = table.Key.Table,
                    Columns = table.Where(row => row.ColumnName is not null).Select(row => new DiagramColumn
                    {
                        Name = row.ColumnName!,
                        DataType = row.TypeText,
                        IsNullable = row.IsNullable,
                        IsPrimaryKey = row.IsPrimaryKey
                    }).ToList()
                })
                .ToList();

            var truncated = false;
            if (columnRows.Count > MaxColumnRows)
            {
                // The last table may be cut short: drop it whole.
                tables.RemoveAt(tables.Count - 1);
                truncated = true;
            }
            if (tables.Count > MaxTables)
            {
                tables.RemoveRange(MaxTables, tables.Count - MaxTables);
                truncated = true;
            }

            var kept = tables.Select(table => (table.Schema, table.Name)).ToHashSet();
            var foreignKeys = keyRows.GroupBy(row => row.Id)
                .Select(key => (First: key.First(), Columns: key))
                .Where(key => kept.Contains((key.First.FromSchema, key.First.FromTable)) && kept.Contains((key.First.ToSchema, key.First.ToTable)))
                .Select(key => new DiagramForeignKey
                {
                    Name = key.First.Name,
                    FromSchema = key.First.FromSchema,
                    FromTable = key.First.FromTable,
                    FromColumns = key.Columns.Select(row => row.FromColumn).ToList(),
                    ToSchema = key.First.ToSchema,
                    ToTable = key.First.ToTable,
                    ToColumns = key.Columns.Select(row => row.ToColumn).ToList()
                })
                .ToList();

            return new DatabaseDiagram { Tables = tables, ForeignKeys = foreignKeys, Truncated = truncated };
        }
    }
}
