using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Providers.MySql
{
    // Refuses everything until the step that shows server activity (2.10i).
    internal sealed class MySqlActivityReader : IActivityReader
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.MySQL, DatabaseFeature.ServerActivity);

        public Task<ServerSessions> GetSessions(CancellationToken ct = default) => throw NotAvailable();
        public Task<IReadOnlyList<ServerLock>> GetLocks(CancellationToken ct = default) => throw NotAvailable();
        public Task<TableSizes> GetTableSizes(CancellationToken ct = default) => throw NotAvailable();
        public Task<bool> CancelQuery(int pid, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MySQL, DatabaseFeature.CancelQuery);
        public Task<bool> TerminateSession(int pid, string? sessionKey, CancellationToken ct = default) => throw NotAvailable();
    }
}
