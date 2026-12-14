namespace MDBNavigator.Providers.Abstractions.TableImport
{
    // What to import where. The rows come separately, one value per column here.
    public class TableImportSpec
    {
        public required string Schema { get; init; }
        public required string Table { get; init; }
        public required TableImportMode Mode { get; init; }
        public required IReadOnlyList<ImportColumn> Columns { get; init; }
    }
}
