using MDBNavigator.Providers.Abstractions;
using System.Collections.Frozen;
using System.Net;

namespace MDBNavigator.Providers.Sqlite
{
    // Registered only when the server has a folder for SQLite files (Sqlite:Folder).
    public class SqliteProvider : IDatabaseProvider
    {
        private readonly SqliteFolder _folder;
        private readonly SqliteWorkPlaces _places;

        public SqliteProvider(SqliteFolder folder, SqliteWorkPlaces places)
        {
            _folder = folder;
            _places = places;
        }

        public ServerType ServerType => ServerType.SQLite;

        // Each is added by the step that builds it. See docs/specs/sqlite.md, "Steps" and decision 20.
        // What changes a file is offered only where Sqlite:AllowWrites is on.
        public IReadOnlySet<DatabaseFeature> Features => _places.Options.AllowWrites ? Writing : Reading;
        private static readonly FrozenSet<DatabaseFeature> Reading = new[] { DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant, DatabaseFeature.Diagram, DatabaseFeature.Plan, DatabaseFeature.CopyToOtherTypes }.ToFrozenSet();
        private static readonly FrozenSet<DatabaseFeature> Writing = [.. Reading, DatabaseFeature.EditData, DatabaseFeature.ImportCsv, DatabaseFeature.CopyTable, DatabaseFeature.CopyFromOtherTypes];

        // No network, so no addresses: the folder is the guard. Of the settings only the database counts.
        public Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IDatabaseClient>(SqliteClient.Open(_folder, _places, databaseName));
        }
    }
}
