using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.SavedQueries.GetSavedQueries
{
    public record GetSavedQueriesQuery(string UserId) : IQuery<IReadOnlyList<SavedQuerySummaryDto>>;

    public class GetSavedQueriesHandler : IQueryHandler<GetSavedQueriesQuery, IReadOnlyList<SavedQuerySummaryDto>>
    {
        private readonly ISavedQueryStore _store;

        public GetSavedQueriesHandler(ISavedQueryStore store)
        {
            _store = store;
        }

        public async Task<IReadOnlyList<SavedQuerySummaryDto>> Handle(GetSavedQueriesQuery request, CancellationToken cancellationToken)
        {
            var queries = await _store.ListAsync(request.UserId, cancellationToken);
            return queries.Select(SavedQueryMapping.ToSummary).ToList();
        }
    }
}
