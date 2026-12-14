using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Workbench.Application.CsvImport
{
    // Source: the 0-based file column. Type: the new column's type (Create); ignored in Append.
    public sealed record CsvImportColumnInput(int Source, string Name, ImportColumnType? Type);

    // What the user chose in the dialog. Columns is in the order the values are written; file columns not listed are skipped.
    public sealed record CsvImportOptions(string Schema, string Table, TableImportMode Mode, CsvDelimiter Delimiter,
        bool HasHeader, bool EmptyAsNull, IReadOnlyList<CsvImportColumnInput> Columns)
    {
        // The provider's view: the columns' names and, in Create, their types.
        public TableImportSpec ToSpec() => new()
        {
            Schema = Schema,
            Table = Table,
            Mode = Mode,
            Columns = Columns.Select(c => new ImportColumn(c.Name, Mode == TableImportMode.Create ? c.Type : null)).ToList(),
        };
    }
}
