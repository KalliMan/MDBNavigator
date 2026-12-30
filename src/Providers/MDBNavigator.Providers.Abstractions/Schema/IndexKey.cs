namespace MDBNavigator.Providers.Abstractions.Schema
{
    // One key of one index, for the AI assistant: an index with three columns gives three, in the index's order.
    public sealed class IndexKey
    {
        public required string Schema { get; init; }
        public required string Table { get; init; }
        public required string Name { get; init; }
        // "primary key", "unique index" or "index".
        public required string Kind { get; init; }
        // What isn't the server's usual index: "gin", "clustered", "nonclustered columnstore", "fulltext". Null: the usual one.
        public string? Method { get; init; }
        // "title", "len DESC", "title(10)", "lower(title)". Null: an expression that the server doesn't show here.
        public string? Key { get; init; }
        // Stored in the index, but not searched by.
        public bool IsIncluded { get; init; }
        // Of an index with only some of the rows: which ones, as the server writes it. "" when it doesn't show that.
        public string? Condition { get; init; }
    }
}
