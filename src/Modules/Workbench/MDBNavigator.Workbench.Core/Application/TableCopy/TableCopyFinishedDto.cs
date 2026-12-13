using MDBNavigator.Workbench.Application.Queries;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    public class TableCopyFinishedDto
    {
        public required string CopyId { get; init; }
        // The query run's enum. On Failed and Cancelled nothing was written to the target.
        public required CommandExecutionStatus Status { get; init; }
        public long RowsCopied { get; init; }
        public long ElapsedMs { get; init; }
        // Source columns that were not copied (append mode: no column of that name in the target).
        public IReadOnlyList<string> SkippedColumns { get; init; } = [];
        public string? Error { get; init; }
        // NotConnected when a server no longer has the connection; otherwise null.
        public string? ErrorCode { get; init; }
    }
}
