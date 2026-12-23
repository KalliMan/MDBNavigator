namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // A column on its way to another database type.
    public sealed class SharedColumn
    {
        public required string Name { get; init; }
        public required SharedType Type { get; init; }
        // The type as the source names it, with its limits ("character varying(20)"), for the review.
        public required string SourceType { get; init; }
        public required bool IsNullable { get; init; }
        // The place in the primary key, from 1; null when it isn't part of it.
        public int? KeyPosition { get; init; }
        // The source numbers this column by itself (identity, serial, AUTO_INCREMENT). Its type holds whole numbers.
        public bool IsNumbered { get; init; }
        // No shared type fits: Type is Text, and the values are the source's own text for them.
        public bool IsAsText { get; init; }
        // Which values of the source's type the shared type can't say, so that they stop the copy: a clause that ends "The copy stops
        // if ", without a full stop: "a date is infinity or before the year 1". Null: it can say them all.
        public string? StopsIf { get; init; }
        // What is lost or different already on the source's side ("The blanks that fill up a char are left out.").
        // Not that it is copied as text: IsAsText says it.
        public IReadOnlyList<TransferRemark> Remarks { get; init; } = [];
    }
}
