namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // A table as its reading half describes it: what the review and the writing half work from. It has no values.
    public sealed class SharedTable
    {
        public required string Schema { get; init; }
        public required string Name { get; init; }
        // In the table's order, without those of LeftOut. A column that the source computes is here like any other.
        public required IReadOnlyList<SharedColumn> Columns { get; init; }
        public IReadOnlyList<LeftOutColumn> LeftOut { get; init; } = [];
        // From the catalog; null when unknown.
        public long? EstimatedRows { get; init; }
        // About the whole table ("The database doesn't allow snapshots, so rows may change while they are read.").
        public IReadOnlyList<TransferRemark> Remarks { get; init; } = [];

        // The primary key's columns in the key's order. Empty without a key, and when one of its columns is left out: the rest of a
        // key names no row, and makes no key.
        public IReadOnlyList<SharedColumn> Key => LeftOut.Any(column => column.IsInKey) ? []
            : Columns.Where(column => column.KeyPosition is not null).OrderBy(column => column.KeyPosition).ToList();
    }
}
