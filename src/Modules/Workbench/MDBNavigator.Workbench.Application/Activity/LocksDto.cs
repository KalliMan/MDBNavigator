using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Workbench.Application.Activity
{
    public class LocksDto
    {
        public required string ConnectionId { get; set; }
        public required string DataSource { get; set; }
        public required IReadOnlyList<ServerLock> Locks { get; set; }
    }
}
