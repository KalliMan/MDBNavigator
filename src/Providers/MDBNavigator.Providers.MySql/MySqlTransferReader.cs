using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.MySql
{
    // MySQL's reading half comes in 2.11h (DatabaseFeature.CopyToOtherTypes). Until then MySqlProvider doesn't declare the
    // feature, and whoever asks anyway is refused here, before anything reaches the server.
    internal sealed class MySqlTransferReader : ITableTransferReader
    {
        public Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MySQL, DatabaseFeature.CopyToOtherTypes);

        public Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MySQL, DatabaseFeature.CopyToOtherTypes);
    }
}
