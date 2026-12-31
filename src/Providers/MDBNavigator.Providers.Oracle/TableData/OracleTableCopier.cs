using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.Oracle
{
    // Until 2.21k.
    internal sealed class OracleTableCopier : ITableCopier
    {
        public Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.Oracle, DatabaseFeature.CopyTable);
    }
}
