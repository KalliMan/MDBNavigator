namespace MDBNavigator.Providers.Abstractions.Activity
{
    // The disk space one table (or materialized view) uses.
    public class TableSize
    {
        public required string Schema { get; init; }
        public required string Name { get; init; }
        // The planner's estimate; null when the table was never analysed.
        public long? EstimatedRows { get; init; }
        public required long TableBytes { get; init; }
        public required long IndexBytes { get; init; }
        public required long TotalBytes { get; init; }
    }
}
