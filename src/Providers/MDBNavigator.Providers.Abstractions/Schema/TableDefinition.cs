using System.Text.Json.Serialization;

namespace MDBNavigator.Providers.Abstractions.Schema
{
    public class TableDefinition
    {
        public required IEnumerable<TableColumn> Columns { get; set; }
        public IEnumerable<TableIndex>? Indexes { get; set; }
        public IEnumerable<TableConstraint>? Constraints { get; set; }
        // MongoDB: from how many documents the columns were read. Null: they are the table's own.
        public int? SampleSize { get; set; }
    }

    public class TableColumn
    {
        public required string ColumnName { get; set; }
        public required string DataType { get; set; }
        public int? MaxLength { get; set; }
        public bool IsNullable { get; set; }
        // MongoDB: how many of the sample's documents have the field.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? SampleCount { get; set; }
    }

    public enum IndexType { Regular = 0, Unique = 1, PrimaryKey = 2, UniqueConstraint = 3 }

    public class TableIndex
    {
        public required string IndexName { get; set; }
        public required bool IsUnique { get; set; }
        public IndexType IndexType { get; set; }
        // MongoDB: its keys and options, as text.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Detail { get; set; }
    }

    public class TableConstraint
    {
        public required string ConstraintName { get; set; }
        public required string ConstraintType { get; set; }
    }
}
