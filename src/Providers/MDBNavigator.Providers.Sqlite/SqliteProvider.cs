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
        public IReadOnlySet<DatabaseFeature> Features => Supported;
        private static readonly FrozenSet<DatabaseFeature> Supported = new[] { DatabaseFeature.RunQueries, DatabaseFeature.Scripts, DatabaseFeature.Autocomplete, DatabaseFeature.Assistant, DatabaseFeature.Diagram, DatabaseFeature.Plan }.ToFrozenSet();

        // No network, so no addresses: the folder is the guard. Of the settings only the database counts.
        public Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IDatabaseClient>(SqliteClient.Open(_folder, _places, databaseName));
        }
    }
}
