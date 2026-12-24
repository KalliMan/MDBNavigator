using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.Sqlite
{
    // Refuses everything until the steps that run scripts (2.13b) and show plans (2.13h).
    internal sealed class SqliteQueryRunner : IQueryRunner
    {
        public IAsyncEnumerable<QueryStreamItem> StreamQuery(string script, int batchSize, int? commandTimeoutSeconds = null, int? maxRowsPerResultSet = null,
            int? maxRowBytes = null, QueryStreamStats? stats = null, Action<QueryNotice>? onNotice = null, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.RunQueries);

        public IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null,
            CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.SQLite, DatabaseFeature.Plan);
    }
}
