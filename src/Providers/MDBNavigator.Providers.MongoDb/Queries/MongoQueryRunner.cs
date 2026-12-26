using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.MongoDb
{
    // Refuses everything until the step that runs commands (2.15c). Plans come as one document from explain(), so StreamPlan stays.
    internal sealed class MongoQueryRunner : IQueryRunner
    {
        public IAsyncEnumerable<QueryStreamItem> StreamQuery(string script, int batchSize, int? commandTimeoutSeconds = null, int? maxRowsPerResultSet = null,
            int? maxRowBytes = null, QueryStreamStats? stats = null, Action<QueryNotice>? onNotice = null, CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MongoDB, DatabaseFeature.RunQueries);

        public IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null,
            CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MongoDB, DatabaseFeature.Plan);
    }
}
