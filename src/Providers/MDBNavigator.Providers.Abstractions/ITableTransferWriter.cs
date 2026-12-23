using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Abstractions
{
    // The writing half of a copy from another database type (DatabaseFeature.CopyFromOtherTypes): says what a table of shared types
    // becomes on this server, and writes it. It knows nothing of the source but what ITableTransferSource says. Of the spec it reads
    // the target's schema and name and the mode.
    // Both throw DatabaseObjectNotFoundException when, in append mode, the target isn't an ordinary or partitioned table.
    public interface ITableTransferWriter
    {
        // Reads the target's catalog and writes nothing. Whatever else speaks against the copy (a name that is taken or too long, a
        // type that can never go into the other) is a remark that blocks it, not an exception, so that the user
        // sees all of it at once.
        Task<TransferReview> Review(SharedTable table, TableCopySpec spec, CancellationToken ct = default);

        // Reviews source.Table again and throws InvalidScriptException with the review's Blocker, if there is one. Then all or
        // nothing, like ITableCopier.CopyFrom, with the same onStarted and onProgress, ChangesKeptException and DbException.
        // TransferValueException: a value that the target's column can't hold. An exception out of the rows is rethrown as it is,
        // after everything is undone.
        // Reads the rows of the columns that it writes, once. When it returns or throws, it no longer reads from the source, also
        // after a stop: the caller disposes the source then.
        // The result's SkippedColumns and Notes are the review's, with source.RowRemarks.
        Task<TableCopyResult> Write(ITableTransferSource source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default);
    }
}
