using MDBNavigator.Providers.Abstractions;
using System.Collections.Frozen;
using System.Net;

namespace MDBNavigator.Providers.Oracle
{
    public class OracleProvider : IDatabaseProvider
    {
        public ServerType ServerType => ServerType.Oracle;

        // Each feature is added by the step that builds it (spec, "Steps").
        public IReadOnlySet<DatabaseFeature> Features => new[]
        {
            DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant, DatabaseFeature.Diagram,
            DatabaseFeature.Plan, DatabaseFeature.ServerActivity, DatabaseFeature.CancelQuery, DatabaseFeature.EditData,
            DatabaseFeature.CopyTable, DatabaseFeature.ImportCsv, DatabaseFeature.CopyToOtherTypes, DatabaseFeature.CopyFromOtherTypes
        }.ToFrozenSet();

        public async Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default)
            => await OracleClient.OpenAsync(settings, addresses, databaseName, ct);
    }
}
