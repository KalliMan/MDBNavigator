using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.MongoDb
{
    // Copying between SQL tables and collections is roadmap step 2.16.
    internal sealed class MongoTransferWriter : ITableTransferWriter
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.MongoDB, DatabaseFeature.CopyFromOtherTypes);

        public Task<TransferReview> Review(SharedTable table, TableCopySpec spec, CancellationToken ct = default) => throw NotAvailable();
        public Task<TableCopyResult> Write(ITableTransferSource source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
            => throw NotAvailable();
    }
}
