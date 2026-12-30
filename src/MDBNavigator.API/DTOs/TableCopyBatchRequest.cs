namespace MDBNavigator.API.DTOs
{
    // Several tables of one schema into new tables of the same names. The two connections may be the same.
    public record TableCopyBatchRequest : TableCopyBatchReviewRequest
    {
        // Unique per batch; identifies it for cancel and in the hub messages.
        public required string CopyId { get; init; }
    }

    // The same without an id: what a copy to another database type would do.
    public record TableCopyBatchReviewRequest
    {
        public required string SourceConnectionId { get; init; }
        public required string SourceDatabase { get; init; }
        public required string SourceSchema { get; init; }
        public required string TargetConnectionId { get; init; }
        public required string TargetDatabase { get; init; }
        public required string TargetSchema { get; init; }
        public required IReadOnlyList<string> Tables { get; init; }
    }
}
