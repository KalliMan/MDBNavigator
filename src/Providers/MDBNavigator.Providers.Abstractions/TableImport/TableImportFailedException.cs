namespace MDBNavigator.Providers.Abstractions.TableImport
{
    // The database refused a row or the commit. Thrown after rolling back. Row: the 1-based data row the database named
    // (COPY's "line N"), null when it named none or the commit failed. Column: the column it named, when it named one.
    // Message: the provider's description of the error, without the place when Row is known (the caller names the place
    // in the file's own terms). The inner exception is the DbException.
    public class TableImportFailedException : Exception
    {
        public TableImportFailedException(long? row, string? column, string message, Exception inner) : base(message, inner)
        {
            Row = row;
            Column = column;
        }

        public long? Row { get; }

        public string? Column { get; }
    }
}
