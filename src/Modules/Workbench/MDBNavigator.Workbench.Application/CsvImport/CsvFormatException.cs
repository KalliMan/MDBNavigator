namespace MDBNavigator.Workbench.Application.CsvImport
{
    // A file the importer can't read as asked. Message is for the user and already names the line when there is one; it
    // never contains a value from the file (the exception middleware logs 4xx messages).
    public class CsvFormatException : Exception
    {
        public CsvFormatException(string message, long? line) : base(message)
        {
            Line = line;
        }

        public long? Line { get; }
    }
}
