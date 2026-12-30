using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.MongoDb
{
    // Collections have no foreign keys, and the app doesn't offer Copy Tables… for them.
    internal sealed class MongoTableSetWriter : ITableSetWriter
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.MongoDB, DatabaseFeature.CopyTable);

        public Task<TableSetKeys> ReadKeys(string schema, IReadOnlyList<string> tables, CancellationToken ct = default) => throw NotAvailable();
        public Task Empty(string schema, IReadOnlyList<string> tables, CancellationToken ct = default) => throw NotAvailable();
    }
}
