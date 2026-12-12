using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Workbench.Application.Activity
{
    public class TableSizesDto
    {
        public required string ConnectionId { get; set; }
        public required string DataSource { get; set; }
        public required string DatabaseName { get; set; }
        public required IReadOnlyList<TableSize> Tables { get; set; }
    }
}
