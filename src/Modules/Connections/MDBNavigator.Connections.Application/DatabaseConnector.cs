using MDBNavigator.Connections.Application.SavedConnections;
using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Connections.Application
{
    // Every database connection opens here: connect, reconnect, a saved connection, and each request on a cached
    // connection. So the guard checks the host and the server type each time, and a name that later resolves
    // somewhere else is caught too.
    public class DatabaseConnector : IDatabaseConnector
    {
        private readonly IEnumerable<IDatabaseProvider> _providers;
        private readonly IConnectionGuard _connectionGuard;
        private readonly IConnectionCache _cache;

        public DatabaseConnector(IEnumerable<IDatabaseProvider> providers, IConnectionGuard connectionGuard, IConnectionCache cache)
        {
            _providers = providers;
            _connectionGuard = connectionGuard;
            _cache = cache;
        }

        // The contract: looks the settings up in the cache.
        public Task<IDatabaseClient> OpenAsync(string sessionId, string connectionId, string? databaseName = null, CancellationToken ct = default)
        {
            if (!_cache.TryGet(sessionId, connectionId, out var settings))
            {
                throw new NotConnectedException("Not Connected! Please reconnect.", connectionId);
            }

            return OpenAsync(settings, databaseName, ct);
        }

        public ServerType? ServerTypeOf(string sessionId, string connectionId)
            => _cache.TryGet(sessionId, connectionId, out var settings) ? settings.ServerType : null;

        // The provider of a server type. NotSupportedException when none is registered (the API answers 400). Oracle's is missing in a
        // build without its driver (MDBNavigator.API.csproj, IncludeOracle).
        public IDatabaseProvider ProviderFor(ServerType serverType)
            => _providers.FirstOrDefault(p => p.ServerType == serverType)
                ?? throw new NotSupportedException(serverType == ServerType.Oracle
                    ? "This build of MDBNavigator has no Oracle support."
                    : $"No provider registered for server type '{serverType}'.");

        // For settings that are not cached yet (the connect test).
        public async Task<IDatabaseClient> OpenAsync(ConnectionSettings settings, string? databaseName = null, CancellationToken ct = default)
        {
            // Reconnect has no validator, and every connection passes here.
            if (settings.EffectiveEncryption.ProblemFor(settings.ServerType) is { } problem)
            {
                throw new ArgumentException(problem);
            }

            if (ServiceName.ProblemFor(settings.ServerType, settings.DatabaseName) is { } serviceProblem)
            {
                throw new ArgumentException(serviceProblem);
            }

            if (settings.IsWithoutSignIn && settings.Password.Length > 0)
            {
                throw new ArgumentException(RememberedPassword.NeedsUserMessage);
            }

            var provider = ProviderFor(settings.ServerType);

            // Without a network there is no host to check: the provider keeps to its own folder. A host would otherwise be accepted
            // and ignored, which looks like a way around the guard.
            var usesNetwork = ServerTypes.UsesNetwork(settings.ServerType);
            if (!usesNetwork && (settings.ServerName.Length > 0 || settings.Port != 0 || settings.UserName.Length > 0 || settings.Password.Length > 0))
            {
                throw new ArgumentException($"A {ServerTypes.NameOf(settings.ServerType)} connection has no host, port, user or password.");
            }

            var addresses = usesNetwork ? await _connectionGuard.GetAllowedAddressesAsync(settings.ServerName, settings.ServerType, ct) : [];
            // A request without a database (the connect test, the database list) opens the connection's default one. Oracle's DatabaseName
            // is the service, not a database: the provider then opens the user's own schema.
            var database = !string.IsNullOrEmpty(databaseName) ? databaseName
                : ServerTypes.DatabaseIsService(settings.ServerType) ? null : settings.DatabaseName;
            return await provider.ConnectAsync(settings, addresses, database, ct);
        }
    }
}
