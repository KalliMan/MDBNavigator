using Dapper;
using System.Data;

namespace MDBNavigator.Providers.SqlServer
{
    internal static class SqlServerCommands
    {
        // Dapper command carrying the request's cancellation token. timeout: seconds, 0 for none, null for the default (30).
        internal static CommandDefinition Command(string sql, object? parameters = null, CancellationToken ct = default, IDbTransaction? transaction = null,
            int? timeout = null)
            => new(sql, parameters, transaction, timeout, cancellationToken: ct);
    }
}
