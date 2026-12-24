namespace MDBNavigator.Workbench.Application.CsvImport
{
    public class CsvPreviewDto
    {
        // The CsvDelimiter name.
        public required string Delimiter { get; set; }
        public required bool HasHeader { get; set; }
        public required string SuggestedTableName { get; set; }
        public required IReadOnlyList<CsvPreviewColumnDto> Columns { get; set; }
        public required IReadOnlyList<string[]> Rows { get; set; }
        public required int RowCount { get; set; }
        public required bool SampleCut { get; set; }
    }

    public class CsvPreviewColumnDto
    {
        public string? Header { get; set; }
        public required string Name { get; set; }
        // The ImportColumnType name.
        public required string Type { get; set; }
        public string? Sample { get; set; }
        // Whether a 64-bit whole number or a double keeps all that the values say (CsvNumberCheck); null when the type isn't one for numbers.
        public bool? IsSafeNumber { get; set; }
    }
}
