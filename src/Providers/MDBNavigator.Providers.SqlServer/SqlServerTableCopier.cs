using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.SqlServer
{
    // Copy Table comes in 2.8l (DatabaseFeature.CopyTable). Until then SqlServerProvider doesn't declare the feature, the
    // UI doesn't offer it, and a hand-made request is refused here (400), before anything reaches the server. A copy
    // reports it as a failed copy over the hub.
    internal sealed class SqlServerTableCopier : ITableCopier
    {
        public Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.CopyTable);
    }
}
