namespace MDBNavigator.Workbench.Application.CsvImport
{
    public class CsvImportScriptDto
    {
        public required string Script { get; set; }
        public required int RowsInScript { get; set; }
        public required bool MoreRows { get; set; }
    }
}
