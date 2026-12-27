using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Providers.MongoDb
{
    // Server activity for MongoDB is on the list for later (spec, "Later").
    internal sealed class MongoActivityReader : IActivityReader
    {
        private static FeatureNotAvailableException NotAvailable() => new(ServerType.MongoDB, DatabaseFeature.ServerActivity);

        public Task<ServerSessions> GetSessions(CancellationToken ct = default) => throw NotAvailable();
        public Task<ServerLocks> GetLocks(CancellationToken ct = default) => throw NotAvailable();
        public Task<TableSizes> GetTableSizes(CancellationToken ct = default) => throw NotAvailable();
        public Task<bool> CancelQuery(int pid, string? sessionKey, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MongoDB, DatabaseFeature.CancelQuery);
        public Task<bool> TerminateSession(int pid, string? sessionKey, CancellationToken ct = default) => throw NotAvailable();
    }
}
