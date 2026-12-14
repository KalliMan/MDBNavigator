namespace MDBNavigator.Providers.Abstractions.TableImport
{
    // One column the rows have a value for, in the rows' order. Type: the new column's type (Create); null in Append,
    // where the table's own type applies.
    public sealed record ImportColumn(string Name, ImportColumnType? Type);
}
