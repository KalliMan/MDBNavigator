using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.MySql
{
    // Refuses everything until the steps that run scripts (2.10b) and show plans (2.10h).
    internal sealed class MySqlQueryRunner : IQueryRunner
    {
        public IAsyncEnumerable<QueryStreamItem> StreamQuery(string script, int batchSize, int? commandTimeoutSeconds = null, int? maxRowsPerResultSet = null,
            int? maxRowBytes = null, QueryStreamStats? stats = null, Action<QueryNotice>? onNotice = null, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MySQL, DatabaseFeature.RunQueries);

        public IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null,
            CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MySQL, DatabaseFeature.Plan);
    }
}
