namespace MDBNavigator.Workbench.Application.TableCopy
{
    public class TableCopyProgressDto
    {
        public required string CopyId { get; init; }
        public required long RowsCopied { get; init; }
        // The source's row estimate from the catalog; null when unknown.
        public long? EstimatedRows { get; init; }
        public required long ElapsedMs { get; init; }
    }
}
