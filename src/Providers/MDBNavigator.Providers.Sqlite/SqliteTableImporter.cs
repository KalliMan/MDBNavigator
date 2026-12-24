using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.Sqlite
{
    // Refuses until the step that imports CSV files (2.13j).
    internal sealed class SqliteTableImporter : ITableImporter
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.SQLite, DatabaseFeature.ImportCsv);

        public Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default)
            => throw NotAvailable();
        public Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default)
            => throw NotAvailable();
    }
}
