namespace MDBNavigator.API.DTOs
{
    // Which table to open for editing. Filter: an optional WHERE condition (the user's own SQL, without the WHERE).
    public record TableRowsRequest
    {
        public required string Database { get; init; }
        public required string Schema { get; init; }
        public required string Table { get; init; }
        public string? Filter { get; init; }
    }
}
