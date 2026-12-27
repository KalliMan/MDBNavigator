using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.MongoDb
{
    // Copying collections is roadmap step 2.16.
    internal sealed class MongoTableCopier : ITableCopier
    {
        public Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec, Func<TableCopyStarted, Task> onStarted,
            Func<long, Task> onProgress, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MongoDB, DatabaseFeature.CopyTable);
    }
}
