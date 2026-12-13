namespace MDBNavigator.Providers.Abstractions.TableCopy
{
    public class TableCopyResult
    {
        public required long RowsCopied { get; init; }
        public required IReadOnlyList<string> SkippedColumns { get; init; }
    }
}
