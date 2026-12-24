using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Sqlite
{
    // Refuses until the step that copies tables (2.13k).
    internal sealed class SqliteTransferWriter : ITableTransferWriter
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.SQLite, DatabaseFeature.CopyFromOtherTypes);

        public Task<TransferReview> Review(SharedTable table, TableCopySpec spec, CancellationToken ct = default) => throw NotAvailable();
        public Task<TableCopyResult> Write(ITableTransferSource source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
            => throw NotAvailable();
    }
}
