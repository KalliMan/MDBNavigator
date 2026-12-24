using MDBNavigator.Providers.Abstractions;
using System.Collections.Frozen;
using System.Net;

namespace MDBNavigator.Providers.Sqlite
{
    // Registered only when the server has a folder for SQLite files (Sqlite:Folder).
    public class SqliteProvider : IDatabaseProvider
    {
        private readonly SqliteFolder _folder;

        public SqliteProvider(SqliteFolder folder)
        {
            _folder = folder;
        }

        public ServerType ServerType => ServerType.SQLite;

        // Each is added by the step that builds it. See docs/specs/sqlite.md, "Steps" and decision 20.
        public IReadOnlySet<DatabaseFeature> Features => Supported;
        private static readonly FrozenSet<DatabaseFeature> Supported = FrozenSet<DatabaseFeature>.Empty;

        // No network, so no addresses: the folder is the guard. Of the settings only the database counts.
        public Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IDatabaseClient>(SqliteClient.Open(_folder, databaseName));
        }
    }
}
