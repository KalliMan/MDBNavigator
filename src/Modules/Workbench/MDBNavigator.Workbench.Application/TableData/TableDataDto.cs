using MDBNavigator.Providers.Abstractions.TableData;

namespace MDBNavigator.Workbench.Application.TableData
{
    public class TableDataDto
    {
        public required string ConnectionId { get; set; }
        public required string DataSource { get; set; }
        public required string DatabaseName { get; set; }
        public required string Schema { get; set; }
        public required string Table { get; set; }
        public required IReadOnlyList<TableDataColumnDto> Columns { get; set; }
        public required bool HasPrimaryKey { get; set; }
        // Why the rows can't be changed, when that isn't a missing primary key.
        public string? ReadOnlyReason { get; set; }
        public required IReadOnlyList<TableRow> Rows { get; set; }
        // More rows match than were returned.
        public required bool HasMore { get; set; }
    }

    // Category and ReadOnly are the enums' names as text: the API writes enums as numbers by default.
    public class TableDataColumnDto
    {
        public required string Name { get; set; }
        public required string DataTypeName { get; set; }
        public required string Category { get; set; }
        public required bool IsNullable { get; set; }
        public int? KeyPosition { get; set; }
        public required bool HasDefault { get; set; }
        public string? ReadOnly { get; set; }
    }
}
