using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.SqlServer
{
    // Running scripts comes in 2.8c (DatabaseFeature.RunQueries) and plans in 2.8i (DatabaseFeature.Plan). Until then
    // SqlServerProvider doesn't declare them, the UI doesn't offer them, and a hand-made request is refused here (400),
    // before anything reaches the server. A run reports it as a failed run over the hub: these are not iterators, so
    // QueryExecution's try block catches the exception where it calls them.
    internal sealed class SqlServerQueryRunner : IQueryRunner
    {
        public IAsyncEnumerable<QueryStreamItem> StreamQuery(
            string script,
            int batchSize,
            int? commandTimeoutSeconds = null,
            int? maxRowsPerResultSet = null,
            int? maxRowBytes = null,
            QueryStreamStats? stats = null,
            Action<QueryNotice>? onNotice = null,
            CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.RunQueries);

        public IAsyncEnumerable<QueryStreamItem> StreamPlan(
            string script,
            bool analyze,
            int? commandTimeoutSeconds = null,
            int? maxRowBytes = null,
            CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Plan);
    }
}
