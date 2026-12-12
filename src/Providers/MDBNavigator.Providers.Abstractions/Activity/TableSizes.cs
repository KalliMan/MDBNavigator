namespace MDBNavigator.Providers.Abstractions.Activity
{
    // The largest tables of the connected database, and how many were left out because another session holds (or waits
    // for) an ACCESS EXCLUSIVE lock on them: measuring a table takes a lock on it, so asking would wait for that session.
    public class TableSizes
    {
        public required IReadOnlyList<TableSize> Tables { get; init; }
        public required int LockedTables { get; init; }
    }
}
