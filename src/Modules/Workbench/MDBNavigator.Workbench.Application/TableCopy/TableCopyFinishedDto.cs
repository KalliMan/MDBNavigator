using MDBNavigator.Workbench.Application.Queries;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    public class TableCopyFinishedDto
    {
        public required string CopyId { get; init; }
        // The query run's enum. On Failed and Cancelled nothing was written to the target, unless ErrorCode says
        // that this isn't known.
        public required CommandExecutionStatus Status { get; init; }
        public long RowsCopied { get; init; }
        public long ElapsedMs { get; init; }
        // Source columns that were not copied (append mode: no column of that name in the target).
        public IReadOnlyList<string> SkippedColumns { get; init; } = [];
        // Sentences for the user about a completed copy: what is different in the target, or not sure.
        public IReadOnlyList<string> Notes { get; init; } = [];
        public string? Error { get; init; }
        // NotConnected when a server no longer has the connection; OutcomeUnknown when the copy failed but rows may have
        // stayed in the target (Error says what to look at); otherwise null.
        public string? ErrorCode { get; init; }
    }
}
