using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.SqlServer
{
    // SQL Server's reading half comes in 2.11f (DatabaseFeature.CopyToOtherTypes). Until then SqlServerProvider doesn't declare the
    // feature, and whoever asks anyway is refused here, before anything reaches the server.
    internal sealed class SqlServerTransferReader : ITableTransferReader
    {
        public Task<SharedTable> Describe(string schema, string table, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.CopyToOtherTypes);

        public Task<ITableTransferSource> Open(string schema, string table, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.CopyToOtherTypes);
    }
}
