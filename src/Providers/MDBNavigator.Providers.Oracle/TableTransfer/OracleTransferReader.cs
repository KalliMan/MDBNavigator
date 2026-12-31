using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.Oracle
{
    // Until 2.21l.
    internal sealed class OracleTransferReader : ITableTransferReader
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.Oracle, DatabaseFeature.CopyToOtherTypes);

        public Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default) => throw NotAvailable();
        public Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default) => throw NotAvailable();
    }
}
