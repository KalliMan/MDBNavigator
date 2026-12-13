namespace MDBNavigator.Providers.Abstractions.TableCopy
{
    // What to copy where. The source is read through the source client, the target through the client that copies.
    public class TableCopySpec
    {
        public required string SourceSchema { get; init; }
        public required string SourceTable { get; init; }
        public required string TargetSchema { get; init; }
        public required string TargetTable { get; init; }
        public required TableCopyMode Mode { get; init; }
    }
}
