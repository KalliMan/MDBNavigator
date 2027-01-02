namespace MDBNavigator.Providers.Abstractions.Activity
{
    // One client session of the server, as the server's own activity view shows it.
    public class ServerSession
    {
        public required int Pid { get; init; }
        // For a server where an id can name another session than the one listed (SQL Server and Oracle give a closed session's id
        // to a new one; MySQL and MariaDB start again after a restart): what tells the two apart. It goes back with a request to
        // cancel the session's query or end it (IActivityReader). null when the id alone is enough (PostgreSQL).
        public string? SessionKey { get; init; }
        public string? Database { get; init; }
        public string? UserName { get; init; }
        public string? ApplicationName { get; init; }
        public string? ClientAddress { get; init; }
        // active, idle, idle in transaction, ... as PostgreSQL names it. SQL Server, MySQL, MariaDB and Oracle also have
        // "rolling back"; Oracle also "killed": ended, and not gone yet.
        public string? State { get; init; }
        // "Lock: transactionid" style: wait_event_type and wait_event (SQL Server: the wait type); null when not waiting.
        public string? WaitEvent { get; init; }
        // Seconds since the current query started (while active), or since the last one did.
        public long? QuerySeconds { get; init; }
        // Seconds the open transaction has lasted; null without one.
        public long? TransactionSeconds { get; init; }
        // Cut to 2,000 characters. "<insufficient privilege>" when the user may not see it.
        public string? Query { get; init; }
        // The sessions this one waits for.
        public required IReadOnlyList<int> BlockedBy { get; init; }
    }
}
