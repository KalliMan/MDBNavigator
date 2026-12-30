namespace MDBNavigator.Providers.Abstractions.TableCopy
{
    public sealed class TableSetKeys
    {
        // Film and film are one table there.
        public required bool IgnoreCase { get; init; }
        public required IReadOnlyList<TableSetKey> Keys { get; init; }
    }

    // The table that holds the key, and the one it points to.
    public sealed record TableSetKey(string FromSchema, string FromTable, string ToSchema, string ToTable);

    // What every provider says when a deletion can't be done, so that they say it in the same words.
    public static class TableSetMessages
    {
        public const string OutcomeUnknown = "The connection to the target server broke while the old rows were being deleted, so it isn't known whether they are gone. Look at the tables before you go on.";

        public static string RowsStayed(string table) => $"Rows of {table} stayed after they were deleted: a trigger may keep them. Nothing was deleted.";
    }
}
