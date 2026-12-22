namespace MDBNavigator.Providers.Abstractions.TableImport
{
    // The database refused a row or the commit, or the provider a value that its column wouldn't hold exactly. Thrown after
    // rolling back. Row: the 1-based data row, as the database named it (COPY's "line N"), null when it named none or the
    // commit failed. Column: the column it named, when it named one. Message: the provider's description of the error,
    // without the place when Row is known (the caller names the place in the file's own terms). The inner exception is the
    // DbException, if there is one.
    public class TableImportFailedException : Exception
    {
        public TableImportFailedException(long? row, string? column, string message, Exception? inner = null) : base(message, inner)
        {
            Row = row;
            Column = column;
        }

        public long? Row { get; }

        public string? Column { get; }

        // The value, when the message doesn't have it: it is the user's data, and a message can reach the log.
        public string? Value { get; init; }

        // What stayed all the same, as a sentence for the user; null when nothing was written. MySQL and MariaDB: what a trigger wrote
        // to a table that can't undo changes, or a new table that couldn't be removed.
        public string? Kept { get; init; }
    }
}
