using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Providers.Oracle
{
    // Until 2.21i.
    internal sealed class OracleActivityReader : IActivityReader
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.Oracle, DatabaseFeature.ServerActivity);

        public Task<ServerSessions> GetSessions(CancellationToken ct = default) => throw NotAvailable();
        public Task<ServerLocks> GetLocks(CancellationToken ct = default) => throw NotAvailable();
        public Task<TableSizes> GetTableSizes(CancellationToken ct = default) => throw NotAvailable();
        public Task<bool> CancelQuery(int pid, string? sessionKey, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.Oracle, DatabaseFeature.CancelQuery);
        public Task<bool> TerminateSession(int pid, string? sessionKey, CancellationToken ct = default) => throw NotAvailable();
    }
}
