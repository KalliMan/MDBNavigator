using Dapper;

namespace MDBNavigator.Providers.Oracle
{
    internal static class OracleCommands
    {
        // The driver has no limit of its own (the other servers' drivers stop after 30 seconds), so a server that goes silent would
        // hold the request for good. For the app's own statements, not for a user's script.
        internal const int TimeoutSeconds = 30;

        // Dapper command carrying the request's cancellation token. Dapper binds by name, which this driver doesn't do by itself.
        internal static CommandDefinition Command(string sql, object? parameters = null, CancellationToken ct = default)
            => new(sql, parameters, commandTimeout: TimeoutSeconds, cancellationToken: ct);
    }
}
