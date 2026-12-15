namespace MDBNavigator.Workbench.Application.CsvImport
{
    // Imported false: nothing was written; Error is a sentence for the user, Line the file line when known. OutcomeUnknown:
    // the connection broke while the rows were being saved, so they may be there; Error says what to look at.
    public class CsvImportResultDto
    {
        public required bool Imported { get; set; }
        public required long RowsImported { get; set; }
        public string? Error { get; set; }
        public long? Line { get; set; }
        public bool OutcomeUnknown { get; set; }
    }
}
