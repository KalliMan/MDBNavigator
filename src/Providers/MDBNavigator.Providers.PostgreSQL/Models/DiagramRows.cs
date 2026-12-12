namespace MDBNavigator.Providers.PostgreSQL.Models
{
    // One row per column of the diagram's tables, as the statement returns it.
    internal class DiagramColumnRow
    {
        public required string SchemaName { get; set; }
        public required string TableName { get; set; }
        public required string ColumnName { get; set; }
        public required string DataType { get; set; }
        public required bool IsNullable { get; set; }
        public required bool IsPrimaryKey { get; set; }
    }

    // A partition and the table it is a partition of (its direct parent: a partitioned table, or a partition itself).
    internal class DiagramPartitionRow
    {
        public required string ChildSchema { get; set; }
        public required string ChildName { get; set; }
        public required string ParentSchema { get; set; }
        public required string ParentName { get; set; }
    }

    // One row per foreign key; the column names of each side are joined with the unit separator (char 31).
    internal class DiagramForeignKeyRow
    {
        public required string Name { get; set; }
        public required string FromSchema { get; set; }
        public required string FromTable { get; set; }
        public required string FromColumns { get; set; }
        public required string ToSchema { get; set; }
        public required string ToTable { get; set; }
        public required string ToColumns { get; set; }
    }
}
