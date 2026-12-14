namespace MDBNavigator.Providers.Abstractions.TableImport
{
    public enum TableImportMode
    {
        // Create the table (it must not exist), then add the rows.
        Create,
        // Add the rows to an existing table.
        Append
    }
}
