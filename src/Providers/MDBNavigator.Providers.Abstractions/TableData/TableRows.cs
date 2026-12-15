namespace MDBNavigator.Providers.Abstractions.TableData
{
    public class TableRow
    {
        // One per column, in column order: the value's text form (col::text), null for SQL NULL. A cut value holds its
        // first maxValueChars characters.
        public required IReadOnlyList<string?> Values { get; init; }
        // Indexes of the values that were cut; null when none was.
        public IReadOnlyList<int>? Cut { get; init; }
    }

    // A table's rows as they were read, ready to be edited.
    public class TableRows
    {
        public required IReadOnlyList<EditableColumn> Columns { get; init; }
        // Whether rows can be told apart by the primary key, and so be changed.
        public required bool HasPrimaryKey { get; init; }
        // Why not, for the user, when the reason is another one than a missing primary key; null otherwise.
        public string? ReadOnlyReason { get; init; }
        public required IReadOnlyList<TableRow> Rows { get; init; }
        // More rows match than were returned.
        public required bool HasMore { get; init; }
    }
}
