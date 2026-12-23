namespace MDBNavigator.Providers.Abstractions.TableTransfer
{
    // A table opened for reading. Disposing ends its transaction and leaves the connection as it was, also after an error; it doesn't
    // close the client.
    public interface ITableTransferSource : IAsyncDisposable
    {
        // As it is inside the picture that the rows come from.
        SharedTable Table { get; }

        // The rows, one value for each of the columns (some or all of Table.Columns, at least one), in that order: null for NULL,
        // else the text that SharedValue.Read would give back unchanged. Each row is an array of its own, which the caller may keep.
        // Can be called once.
        // Throws, from the enumeration: TransferValueException for a value that its type can't say; InvalidScriptException when the
        // connection to the source broke (saying that it was the source's) or when the source finds, after the last row and before
        // the enumeration ends, that the rows can't be trusted (the table was changed meanwhile). So who gets to the end has all rows.
        // A DbException is the source server's own refusal (no right to read, its limit for a statement's time), as in ITableCopier.
        // A stop that the server doesn't answer to in time may close the connection.
        // Ends soon after ct is cancelled, and disposing the enumerator early doesn't read the rest of the table.
        IAsyncEnumerable<string?[]> ReadRows(IReadOnlyList<SharedColumn> columns, CancellationToken ct = default);

        // What only reading the rows could tell. Empty until the enumeration has ended.
        IReadOnlyList<TransferRemark> RowRemarks { get; }
    }
}
