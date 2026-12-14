using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.SqlServer
{
    // Import CSV comes in 2.8m (DatabaseFeature.ImportCsv). Until then SqlServerProvider doesn't declare the feature, the
    // UI doesn't offer it, and a hand-made request is refused here (400), before anything reaches the server.
    internal sealed class SqlServerTableImporter : ITableImporter
    {
        public Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.ImportCsv);

        public Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.ImportCsv);
    }
}
