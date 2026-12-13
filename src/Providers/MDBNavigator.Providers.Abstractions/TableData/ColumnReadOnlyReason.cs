namespace MDBNavigator.Providers.Abstractions.TableData
{
    // Why a column of a table can't be written from the grid.
    public enum ColumnReadOnlyReason
    {
        // GENERATED ALWAYS AS (...) STORED (or VIRTUAL): the server computes it.
        Generated,
        // GENERATED ALWAYS AS IDENTITY: the server numbers it; BY DEFAULT identity columns are writable.
        Identity,
        // bytea: shown as \x hex, too easy to break by hand.
        Binary
    }
}
