using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Oracle
{
    // Until 2.21l.
    internal sealed class OracleTransferWriter : ITableTransferWriter
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.Oracle, DatabaseFeature.CopyFromOtherTypes);

        public Task<TransferReview> Review(SharedTable table, TableCopySpec spec, CancellationToken ct = default) => throw NotAvailable();
        public Task<TableCopyResult> Write(ITableTransferSource source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default) => throw NotAvailable();
    }
}
