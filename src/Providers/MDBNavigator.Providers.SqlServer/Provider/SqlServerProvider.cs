using MDBNavigator.Providers.Abstractions;
using System.Collections.Frozen;
using System.Net;

namespace MDBNavigator.Providers.SqlServer
{
    public class SqlServerProvider : IDatabaseProvider
    {
        public ServerType ServerType => ServerType.MSSQLServer;

        // Connecting and the tree need no feature; running scripts came in 2.8c, scripts from the tree in 2.8f, autocomplete
        // in 2.8g, and with it the assistant, which reads the same names; the diagram in 2.8h; plans in 2.8i;
        // server activity in 2.8j; edit data in 2.8k; copying a table in 2.8l; importing CSV in 2.8m; taking tables of
        // other database types in 2.11c, and giving them in 2.11f. Only CancelQuery is missing (T-SQL can't do it).
        public IReadOnlySet<DatabaseFeature> Features { get; } = new[]
        {
            DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant,
            DatabaseFeature.Diagram, DatabaseFeature.Plan, DatabaseFeature.ServerActivity, DatabaseFeature.EditData, DatabaseFeature.CopyTable,
            DatabaseFeature.ImportCsv, DatabaseFeature.CopyToOtherTypes, DatabaseFeature.CopyFromOtherTypes, DatabaseFeature.DatabaseScripts
        }.ToFrozenSet();

        public async Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default)
            => await SqlServerClient.OpenAsync(settings, addresses, databaseName, ct);
    }
}
