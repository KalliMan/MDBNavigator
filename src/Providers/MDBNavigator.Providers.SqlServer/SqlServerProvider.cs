using MDBNavigator.Providers.Abstractions;
using System.Collections.Frozen;
using System.Net;

namespace MDBNavigator.Providers.SqlServer
{
    public class SqlServerProvider : IDatabaseProvider
    {
        public ServerType ServerType => ServerType.MSSQLServer;

        // None yet: connecting and the tree need no feature. Each later step of 2.8 adds the one it builds (spec decision 12).
        public IReadOnlySet<DatabaseFeature> Features => FrozenSet<DatabaseFeature>.Empty;

        public async Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default)
            => await SqlServerClient.OpenAsync(settings, addresses, databaseName, ct);
    }
}
