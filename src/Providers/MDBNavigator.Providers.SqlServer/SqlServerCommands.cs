using Dapper;
using System.Data;

namespace MDBNavigator.Providers.SqlServer
{
    internal static class SqlServerCommands
    {
        // Dapper command carrying the request's cancellation token.
        internal static CommandDefinition Command(string sql, object? parameters = null, CancellationToken ct = default, IDbTransaction? transaction = null)
            => new(sql, parameters, transaction, cancellationToken: ct);
    }
}
