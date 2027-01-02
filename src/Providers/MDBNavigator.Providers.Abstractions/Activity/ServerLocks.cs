namespace MDBNavigator.Providers.Abstractions.Activity
{
    // The locks of the server's other sessions, and whether the server lists only some of them.
    public class ServerLocks
    {
        public required IReadOnlyList<ServerLock> Locks { get; init; }
        // True when the server lists a lock only while some session waits for it: then the list holds the locks that are
        // waited for and the waits, and an empty list doesn't mean that nothing is locked. MariaDB (INNODB_LOCKS) does so;
        // PostgreSQL, SQL Server, MySQL and Oracle list every lock.
        public bool OnlyWaitedFor { get; init; }
        // As ServerSessions.Instance.
        public string? Instance { get; init; }
    }
}
