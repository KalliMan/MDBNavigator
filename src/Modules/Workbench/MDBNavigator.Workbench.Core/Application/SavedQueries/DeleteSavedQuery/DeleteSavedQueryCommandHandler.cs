using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.SavedQueries.DeleteSavedQuery
{
    public class DeleteSavedQueryCommandHandler : ICommandHandler<DeleteSavedQueryCommand>
    {
        private readonly ISavedQueryStore _store;

        public DeleteSavedQueryCommandHandler(ISavedQueryStore store)
        {
            _store = store;
        }

        public async Task Handle(DeleteSavedQueryCommand request, CancellationToken cancellationToken)
        {
            if (!await _store.DeleteAsync(request.UserId, request.Id, cancellationToken))
            {
                throw new ObjectNotFoundException("Saved query not found.");
            }
        }
    }
}
