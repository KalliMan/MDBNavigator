using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Workbench.Application.Activity
{
    public class LocksDto
    {
        public required string ConnectionId { get; set; }
        public required string DataSource { get; set; }
        public required IReadOnlyList<ServerLock> Locks { get; set; }
        // The server lists a lock only while some session waits for it (ServerLocks.OnlyWaitedFor): MariaDB.
        public bool OnlyWaitedFor { get; set; }
        // As SessionsDto.Instance.
        public string? Instance { get; set; }
    }
}
