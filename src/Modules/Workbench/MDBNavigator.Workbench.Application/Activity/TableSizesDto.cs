using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Workbench.Application.Activity
{
    public class TableSizesDto
    {
        public required string ConnectionId { get; set; }
        public required string DataSource { get; set; }
        public required string DatabaseName { get; set; }
        public required IReadOnlyList<TableSize> Tables { get; set; }
        // Tables left out because another session holds an exclusive lock on them.
        public required int LockedTables { get; set; }
        // The sizes are from the last statistics (TableSizes.IsEstimate), and so many tables have none: Oracle.
        public bool IsEstimate { get; set; }
        public int UnknownTables { get; set; }
    }
}
