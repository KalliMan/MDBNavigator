namespace MDBNavigator.Providers.Abstractions.TableCopy
{
    public enum TableCopyMode
    {
        // Create the target table (it must not exist), then copy the rows.
        Create,
        // Add the rows to an existing table, matching columns by name.
        Append
    }
}
