namespace MDBNavigator.Workbench.Application.CsvImport
{
    // Imported false: nothing was written; Error is a sentence for the user, Line the file line when known.
    public class CsvImportResultDto
    {
        public required bool Imported { get; set; }
        public required long RowsImported { get; set; }
        public string? Error { get; set; }
        public long? Line { get; set; }
    }
}
