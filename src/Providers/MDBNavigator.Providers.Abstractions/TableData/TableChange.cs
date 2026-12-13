namespace MDBNavigator.Providers.Abstractions.TableData
{
    public enum TableChangeKind { Insert, Update, Delete }

    public class CellChange
    {
        public required string Column { get; init; }
        // The new value's text; null for SQL NULL.
        public string? Value { get; init; }
        // Update only: the value as it was loaded (text form; null for NULL). Used to catch a change made by someone else.
        public string? Original { get; init; }
    }

    // One row to insert, update or delete.
    public class TableChange
    {
        public required TableChangeKind Kind { get; init; }
        // Update and delete: the primary key's values as loaded, in key order (KeyPosition). Null for insert.
        public IReadOnlyList<string>? Key { get; init; }
        // Insert: the columns given a value (others get their DEFAULT). Update: the changed columns. Delete: empty.
        public required IReadOnlyList<CellChange> Cells { get; init; }
    }
}
