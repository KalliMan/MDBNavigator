using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Workbench.Application.Queries
{
    public enum CommandExecutionStatus
    {
        Completed,
        Failed,
        Cancelled
    }

    public class CommandFinishedDto
    {
        public required string ExecutionId { get; init; }
        public required CommandExecutionStatus Status { get; init; }
        public long RowCount { get; init; }
        public int RecordsAffected { get; init; }
        public long ElapsedMs { get; init; }
        public bool Truncated { get; init; }
        public string? Error { get; init; }
        // A failed run whose error the database placed in the script: the 0-based index of that place in the script as
        // the browser sent it, in UTF-16 code units. null otherwise.
        public int? ErrorOffset { get; init; }
        // NotConnected when the run could not start because the server no longer has the connection; otherwise null.
        public string? ErrorCode { get; init; }
        // What the run may have changed in the tree, in every outcome. null when the provider doesn't say (only MongoDB's does) or
        // nothing was.
        public IReadOnlyList<ChangedObject>? ChangedObjects { get; init; }
    }
}
