namespace MDBNavigator.Providers.Abstractions.TableData
{
    // Why a column of a table can't be written from the grid.
    public enum ColumnReadOnlyReason
    {
        // GENERATED ALWAYS AS (...) STORED (or VIRTUAL): the server computes it.
        Generated,
        // GENERATED ALWAYS AS IDENTITY (SQL Server: every identity column): the server numbers it; BY DEFAULT identity
        // columns are writable.
        Identity,
        // bytea (SQL Server: binary and CLR types; Oracle: RAW, BLOB): shown as hex, too easy to break by hand.
        Binary,
        // SQL Server: encrypted (Always Encrypted), or masked for this login, so what is shown isn't the value.
        Hidden,
        // SQL Server and Oracle: a type whose values can't be written back from their text (sql_variant, vector; XMLTYPE, LONG).
        Unsupported
    }
}
