using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.MongoDb
{
    // Copying between SQL tables and collections is roadmap step 2.16.
    internal sealed class MongoTransferReader : ITableTransferReader
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.MongoDB, DatabaseFeature.CopyToOtherTypes);

        public Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default) => throw NotAvailable();
        public Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default) => throw NotAvailable();
    }
}
