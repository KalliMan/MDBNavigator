using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.Oracle
{
    // Running scripts comes with 2.21b, plans with 2.21h.
    internal sealed class OracleQueryRunner : IQueryRunner
    {
        public IAsyncEnumerable<QueryStreamItem> StreamQuery(string script, int batchSize, int? commandTimeoutSeconds = null, int? maxRowsPerResultSet = null,
            int? maxRowBytes = null, QueryStreamStats? stats = null, Action<QueryNotice>? onNotice = null, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.Oracle, DatabaseFeature.RunQueries);

        public IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null,
            CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.Oracle, DatabaseFeature.Plan);
    }
}
