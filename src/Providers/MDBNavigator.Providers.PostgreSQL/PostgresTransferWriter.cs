using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.PostgreSQL
{
    // PostgreSQL's writing half comes in 2.11g (DatabaseFeature.CopyFromOtherTypes). Until then PostgresProvider doesn't declare the
    // feature, and whoever asks anyway is refused here, before anything reaches the server.
    internal sealed class PostgresTransferWriter : ITableTransferWriter
    {
        public Task<TransferReview> Review(SharedTable table, TableCopySpec spec, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.PostgreSQL, DatabaseFeature.CopyFromOtherTypes);

        public Task<TableCopyResult> Write(ITableTransferSource source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.PostgreSQL, DatabaseFeature.CopyFromOtherTypes);
    }
}
