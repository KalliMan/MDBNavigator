using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.Oracle
{
    // Until 2.21k.
    internal sealed class OracleTableImporter : ITableImporter
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.Oracle, DatabaseFeature.ImportCsv);

        public Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default) => throw NotAvailable();
        public Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default) => throw NotAvailable();
    }
}
