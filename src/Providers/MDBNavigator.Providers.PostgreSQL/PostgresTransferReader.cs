using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.PostgreSQL
{
    // PostgreSQL's reading half comes in 2.11b (DatabaseFeature.CopyToOtherTypes). Until then PostgresProvider doesn't declare the
    // feature, and whoever asks anyway is refused here, before anything reaches the server.
    internal sealed class PostgresTransferReader : ITableTransferReader
    {
        public Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.PostgreSQL, DatabaseFeature.CopyToOtherTypes);

        public Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.PostgreSQL, DatabaseFeature.CopyToOtherTypes);
    }
}
