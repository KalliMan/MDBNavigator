using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.MySql
{
    // Refuses until the step that imports CSV files (2.10l).
    internal sealed class MySqlTableImporter : ITableImporter
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.MySQL, DatabaseFeature.ImportCsv);

        public Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default)
            => throw NotAvailable();
        public Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default)
            => throw NotAvailable();
    }
}
