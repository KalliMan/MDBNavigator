namespace MDBNavigator.Providers.Abstractions.Activity
{
    // One lock held or waited for by a client session.
    public class ServerLock
    {
        public required int Pid { get; init; }
        public string? UserName { get; init; }
        public string? Database { get; init; }
        // relation, transactionid, tuple, advisory, ...
        public required string LockType { get; init; }
        public required string Mode { get; init; }
        public required bool Granted { get; init; }
        // schema.table for a lock on a relation of the connected database; null otherwise.
        public string? Relation { get; init; }
        // Cut to 500 characters.
        public string? Query { get; init; }
    }
}
