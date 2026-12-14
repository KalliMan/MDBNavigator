using MDBNavigator.Providers.Abstractions;
using System.Collections.Frozen;
using System.Net;

namespace MDBNavigator.Providers.SqlServer
{
    public class SqlServerProvider : IDatabaseProvider
    {
        public ServerType ServerType => ServerType.MSSQLServer;

        // Connecting and the tree need no feature; running scripts came in 2.8c. Each later step of 2.8 adds the one it
        // builds (spec decision 12).
        public IReadOnlySet<DatabaseFeature> Features { get; } = new[] { DatabaseFeature.RunQueries }.ToFrozenSet();

        public async Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default)
            => await SqlServerClient.OpenAsync(settings, addresses, databaseName, ct);
    }
}
