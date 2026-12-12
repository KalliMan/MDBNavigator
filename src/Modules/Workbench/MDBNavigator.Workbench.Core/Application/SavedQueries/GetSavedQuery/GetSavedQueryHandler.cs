using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.SavedQueries.GetSavedQuery
{
    public record GetSavedQueryQuery(string UserId, Guid Id) : IQuery<SavedQueryDto>;

    public class GetSavedQueryHandler : IQueryHandler<GetSavedQueryQuery, SavedQueryDto>
    {
        private readonly ISavedQueryStore _store;

        public GetSavedQueryHandler(ISavedQueryStore store)
        {
            _store = store;
        }

        public async Task<SavedQueryDto> Handle(GetSavedQueryQuery request, CancellationToken cancellationToken)
        {
            // Not found and "belongs to someone else" look the same, so ids don't reveal that a row exists.
            var query = await _store.FindAsync(request.UserId, request.Id, cancellationToken)
                ?? throw new ObjectNotFoundException("Saved query not found.");
            return SavedQueryMapping.ToDto(query);
        }
    }
}
