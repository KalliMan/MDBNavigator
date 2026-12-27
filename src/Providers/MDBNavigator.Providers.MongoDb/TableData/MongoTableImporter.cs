using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.MongoDb
{
    // Importing into a collection is on the list for later (spec, "Later").
    internal sealed class MongoTableImporter : ITableImporter
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.MongoDB, DatabaseFeature.ImportCsv);

        public Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default)
            => throw NotAvailable();
        public Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default)
            => throw NotAvailable();
    }
}
