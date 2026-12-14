using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Providers.SqlServer
{
    // Server activity comes in 2.8j (DatabaseFeature.ServerActivity). Until then SqlServerProvider doesn't declare the
    // feature, the UI doesn't offer it, and a hand-made request is refused here (400), before anything reaches the server.
    // Cancelling another session's query (DatabaseFeature.CancelQuery) never comes: T-SQL can't cancel another
    // session's query, only end the session.
    internal sealed class SqlServerActivityReader : IActivityReader
    {
        public Task<IReadOnlyList<ServerSession>> GetSessions(CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.ServerActivity);

        public Task<IReadOnlyList<ServerLock>> GetLocks(CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.ServerActivity);

        public Task<TableSizes> GetTableSizes(CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.ServerActivity);

        public Task<bool> CancelQuery(int pid, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.CancelQuery);

        public Task<bool> TerminateSession(int pid, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.ServerActivity);
    }
}
