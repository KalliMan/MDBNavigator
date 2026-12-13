namespace MDBNavigator.Providers.Abstractions.TableCopy
{
    // Reported once, after the checks and before the first row.
    public class TableCopyStarted
    {
        // The source's row estimate from the catalog; null when unknown (never analyzed, partitioned).
        public long? EstimatedRows { get; init; }
        // Source columns that are not copied (append mode: no target column of that name). Empty in create mode.
        public required IReadOnlyList<string> SkippedColumns { get; init; }
    }
}
