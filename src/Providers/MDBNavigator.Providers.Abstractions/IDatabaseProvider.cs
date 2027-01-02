using System.Net;

namespace MDBNavigator.Providers.Abstractions
{
    // One per database server type (PostgreSQL, MS SQL Server, MySQL and MariaDB, SQLite, MongoDB and FerretDB,
    // Oracle). The app picks the provider by ServerType.
    public interface IDatabaseProvider
    {
        ServerType ServerType { get; }

        // What this provider's clients can do beyond connecting and browsing (DatabaseFeature). The connect result lists them.
        IReadOnlySet<DatabaseFeature> Features { get; }

        // Connects to one of the addresses (tried in order), never to settings.ServerName: the addresses are the ones
        // IConnectionGuard checked, and resolving the name again could give a different one. The name is used only to compare
        // it with the server's certificate (settings.EffectiveEncryption), never to connect. databaseName null: the server's default,
        // for Oracle the user's own schema.
        Task<IDatabaseClient> ConnectAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName = null, CancellationToken ct = default);
    }
}
