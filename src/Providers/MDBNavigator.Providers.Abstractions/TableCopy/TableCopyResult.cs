namespace MDBNavigator.Providers.Abstractions.TableCopy
{
    public class TableCopyResult
    {
        public required long RowsCopied { get; init; }
        public required IReadOnlyList<string> SkippedColumns { get; init; }
        // Sentences for the user: what is different in the target, or not sure. PostgreSQL has none.
        public IReadOnlyList<string> Notes { get; init; } = [];
    }
}
