using MDBNavigator.Providers.Abstractions;
using System.Collections.Frozen;
using System.Net;

namespace MDBNavigator.Providers.MongoDb
{
    public class MongoProvider : IDatabaseProvider
    {
        public ServerType ServerType => ServerType.MongoDB;

        private static readonly FrozenSet<DatabaseFeature> Declared = [DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant];

        // Each feature is added by the step that builds it (spec, "Steps").
        public IReadOnlySet<DatabaseFeature> Features => Declared;

        public async Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default)
            => await MongoDatabaseClient.OpenAsync(settings, addresses, databaseName, ct);
    }
}
