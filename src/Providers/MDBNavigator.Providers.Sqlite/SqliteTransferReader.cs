using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Sqlite
{
    // Refuses until the step that copies tables (2.13k).
    internal sealed class SqliteTransferReader : ITableTransferReader
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.SQLite, DatabaseFeature.CopyToOtherTypes);

        public Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default) => throw NotAvailable();
        public Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default) => throw NotAvailable();
    }
}
