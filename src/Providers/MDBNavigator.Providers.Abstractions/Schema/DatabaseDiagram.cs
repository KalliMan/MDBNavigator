namespace MDBNavigator.Providers.Abstractions.Schema
{
    // What a diagram of one database needs: its tables with their columns, and the foreign keys between them.
    public class DatabaseDiagram
    {
        public required IReadOnlyList<DiagramTable> Tables { get; init; }
        // Only keys whose both ends are among Tables.
        public required IReadOnlyList<DiagramForeignKey> ForeignKeys { get; init; }
        // True when the database has more tables than a diagram takes.
        public required bool Truncated { get; init; }
    }

    public class DiagramTable
    {
        public required string Schema { get; init; }
        public required string Name { get; init; }
        public required IReadOnlyList<DiagramColumn> Columns { get; init; }
    }

    public class DiagramColumn
    {
        public required string Name { get; init; }
        public required string DataType { get; init; }
        public required bool IsNullable { get; init; }
        public required bool IsPrimaryKey { get; init; }
    }

    public class DiagramForeignKey
    {
        // Empty for a SQLite key declared without a name.
        public required string Name { get; init; }
        // The table that holds the key (the "many" side) ...
        public required string FromSchema { get; init; }
        public required string FromTable { get; init; }
        public required IReadOnlyList<string> FromColumns { get; init; }
        // ... and the table it points to. Columns pair up by position.
        public required string ToSchema { get; init; }
        public required string ToTable { get; init; }
        public required IReadOnlyList<string> ToColumns { get; init; }
    }
}
