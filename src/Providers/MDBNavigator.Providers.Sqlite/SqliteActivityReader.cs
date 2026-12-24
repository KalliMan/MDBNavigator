using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Providers.Sqlite
{
    // SQLite has no server and no sessions, so this never becomes available.
    internal sealed class SqliteActivityReader : IActivityReader
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.SQLite, DatabaseFeature.ServerActivity);

        public Task<ServerSessions> GetSessions(CancellationToken ct = default) => throw NotAvailable();
        public Task<ServerLocks> GetLocks(CancellationToken ct = default) => throw NotAvailable();
        public Task<TableSizes> GetTableSizes(CancellationToken ct = default) => throw NotAvailable();
        public Task<bool> CancelQuery(int pid, string? sessionKey, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.CancelQuery);
        public Task<bool> TerminateSession(int pid, string? sessionKey, CancellationToken ct = default) => throw NotAvailable();
    }
}
