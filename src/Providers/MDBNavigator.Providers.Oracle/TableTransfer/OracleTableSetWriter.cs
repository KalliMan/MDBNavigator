using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.Oracle
{
    // Until 2.21k.
    internal sealed class OracleTableSetWriter : ITableSetWriter
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.Oracle, DatabaseFeature.CopyFromOtherTypes);

        public Task<TableSetKeys> ReadKeys(string schema, IReadOnlyList<string> tables, CancellationToken ct = default) => throw NotAvailable();
        public Task Empty(string schema, IReadOnlyList<string> tables, CancellationToken ct = default) => throw NotAvailable();
    }
}
