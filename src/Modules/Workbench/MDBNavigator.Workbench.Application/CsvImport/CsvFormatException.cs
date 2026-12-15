namespace MDBNavigator.Workbench.Application.CsvImport
{
    // A file the importer can't read as asked, or a value in it that the database wouldn't take. Message is for the user and
    // already names the line when there is one; it never contains a value from the file (the exception middleware logs 4xx
    // messages). MessageWithValue is for the answer alone.
    public class CsvFormatException : Exception
    {
        public CsvFormatException(string message, long? line, string? value = null) : base(message)
        {
            Line = line;
            MessageWithValue = value is null ? message : $"{message} The value is \"{value}\".";
        }

        public long? Line { get; }

        public string MessageWithValue { get; }
    }
}
