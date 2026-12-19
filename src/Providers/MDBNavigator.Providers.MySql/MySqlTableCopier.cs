using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.MySql
{
    // Refuses until the step that copies tables (2.10k).
    internal sealed class MySqlTableCopier : ITableCopier
    {
        public Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec, Func<TableCopyStarted, Task> onStarted,
            Func<long, Task> onProgress, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MySQL, DatabaseFeature.CopyTable);
    }
}
