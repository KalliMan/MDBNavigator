using Dapper;

namespace MDBNavigator.Providers.MySql
{
    internal static class MySqlCommands
    {
        // Dapper command carrying the request's cancellation token.
        internal static CommandDefinition Command(string sql, object? parameters = null, CancellationToken ct = default)
            => new(sql, parameters, cancellationToken: ct);
    }
}
