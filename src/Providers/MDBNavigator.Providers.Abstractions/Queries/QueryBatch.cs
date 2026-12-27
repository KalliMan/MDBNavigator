namespace MDBNavigator.Providers.Abstractions.Queries
{
    // DataTypeName: what the database calls the type ("jsonb", "numeric(10, 2)"). For display only.
    public record ColumnInfo(string Name, DbTypeCategory Category, string DataTypeName);

    public class QueryBatch : QueryStreamItem
    {
        // The statement whose result set this is (the StatementIndex of its StatementStarted).
        public required int StatementIndex { get; init; }
        // The result set's number in the run: 0 for the run's first result set, then 1, 2, ... in the order they start,
        // without gaps. A statement may have none (DDL, an UPDATE without RETURNING) or, on some servers, several (a T-SQL
        // batch), so this is not the statement's index.
        public required int ResultSetIndex { get; init; }
        public required bool IsFirstBatch { get; init; }
        public required bool IsLastBatch { get; init; }
        public required int BatchIndex { get; init; }
        // The first batch has them. On a later batch: null when nothing changed, else the whole list again, which holds for all rows of the
        // result set, also those already sent. Columns are only added at the end, and never renamed, moved or removed; a known one may
        // have another category and type. Only MongoDB sends it again, whose documents don't all have the same fields: a row sent before a
        // column was known is shorter than the list, and has no value there.
        public IReadOnlyList<ColumnInfo>? Columns { get; init; }
        public required IReadOnlyList<object?[]> Rows { get; init; }
        // On the last batch only: the result set has more rows than the row limit, and stops here.
        public bool Truncated { get; init; }
        // On the last batch only, with Truncated: the provider is still reading the statement's remaining rows
        // (and throwing them away), so the next statement starts when that is done.
        public bool SkippingRest { get; init; }
    }
}
