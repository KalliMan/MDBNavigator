using MDBNavigator.Workbench.Application.Queries;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    public enum BatchTableStatus { Completed, Failed, Cancelled, NotStarted }

    // What a batch does with the tables of the target: makes new ones, adds the rows to them, or deletes their rows first.
    public enum BatchCopyMode { Create, Append, Replace }

    // What a batch is at. Before the copying, a Replace checks every table and deletes the old rows.
    public enum BatchStep { Copying, Checking, Emptying }

    // What became of the rows that a Replace was to delete.
    public enum BatchOldRows { Kept, Deleted, Unknown }

    // One table of a batch, when it is over or was never begun.
    public class TableCopyBatchTableDto
    {
        public required string Table { get; init; }
        // On Failed and Cancelled nothing of this table was written, unless ErrorCode says that this isn't known.
        public required BatchTableStatus Status { get; init; }
        public long RowsCopied { get; init; }
        public IReadOnlyList<string> Notes { get; init; } = [];
        public string? Error { get; init; }
        // As TableCopyFinishedDto.ErrorCode.
        public string? ErrorCode { get; init; }
    }

    public class TableCopyBatchProgressDto
    {
        public required string CopyId { get; init; }
        // The table being copied, or checked: its place in the request's list. 0 while the old rows are deleted.
        public required int Index { get; init; }
        public BatchStep Step { get; init; }
        public required long RowsCopied { get; init; }
        public long? EstimatedRows { get; init; }
        // Of the whole batch.
        public required long ElapsedMs { get; init; }
    }

    public class TableCopyBatchTableFinishedDto
    {
        public required string CopyId { get; init; }
        public required int Index { get; init; }
        public required TableCopyBatchTableDto Table { get; init; }
    }

    public class TableCopyBatchFinishedDto
    {
        public required string CopyId { get; init; }
        // Completed: every table. Cancelled: stopped before that. Failed: anything else.
        public required CommandExecutionStatus Status { get; init; }
        public required long ElapsedMs { get; init; }
        // All tables in the request's order, so that a browser that missed messages still gets the whole result.
        public required IReadOnlyList<TableCopyBatchTableDto> Tables { get; init; }
        // Why the batch as a whole did not run as asked: a refusal, or a deletion that failed.
        public string? Error { get; init; }
        // NotConnected or OutcomeUnknown.
        public string? ErrorCode { get; init; }
        // Null when the mode isn't Replace.
        public BatchOldRows? OldRows { get; init; }
    }

    public class TableCopyBatchReviewDto
    {
        // The first tables of the request, in its order; fewer than were asked for when the time was over. Never empty.
        public required IReadOnlyList<TableCopyBatchTableReviewDto> Tables { get; init; }
    }

    public class TableCopyBatchTableReviewDto
    {
        public required string Table { get; init; }
        // Null when this table could not be reviewed; Error says why.
        public TableCopyReviewDto? Review { get; init; }
        public string? Error { get; init; }
    }
}
