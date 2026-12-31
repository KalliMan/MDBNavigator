using MDBNavigator.Providers.Abstractions;
using System.Collections.Frozen;
using System.Net;

namespace MDBNavigator.Providers.PostgreSQL
{
    public class PostgresProvider : IDatabaseProvider
    {
        public ServerType ServerType => ServerType.PostgreSQL;

        // Named one by one, so that a new feature isn't declared before it is built.
        public IReadOnlySet<DatabaseFeature> Features { get; } = new[]
        {
            DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant,
            DatabaseFeature.Diagram, DatabaseFeature.Plan, DatabaseFeature.ServerActivity, DatabaseFeature.CancelQuery,
            DatabaseFeature.EditData, DatabaseFeature.CopyTable, DatabaseFeature.ImportCsv, DatabaseFeature.CopyToOtherTypes,
            DatabaseFeature.CopyFromOtherTypes, DatabaseFeature.DatabaseScripts
        }.ToFrozenSet();

        public async Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default)
            => await PostgresClient.OpenAsync(settings, addresses, databaseName, ct);
    }
}
