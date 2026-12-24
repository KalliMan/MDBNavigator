using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.Sqlite
{
    // Refuses until the step that copies tables (2.13k).
    internal sealed class SqliteTableCopier : ITableCopier
    {
        public Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec, Func<TableCopyStarted, Task> onStarted,
            Func<long, Task> onProgress, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.CopyTable);
    }
}
