using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Domain;

namespace MDBNavigator.Workbench.Application.SavedQueries.UpdateSavedQuery
{
    public class UpdateSavedQueryCommandHandler : ICommandHandler<UpdateSavedQueryCommand, SavedQueryDto>
    {
        private readonly ISavedQueryStore _store;

        public UpdateSavedQueryCommandHandler(ISavedQueryStore store)
        {
            _store = store;
        }

        public async Task<SavedQueryDto> Handle(UpdateSavedQueryCommand request, CancellationToken cancellationToken)
        {
            var entity = await _store.FindAsync(request.UserId, request.Id, cancellationToken)
                ?? throw new ObjectNotFoundException("Saved query not found.");

            // The query may keep its own name (exceptId), so saving it unchanged is not a conflict.
            if (await _store.NameExistsAsync(request.UserId, SavedQuery.NormalizeName(request.Input.Name), request.Id, cancellationToken))
            {
                throw SavedQueryMapping.NameTaken(request.Input.Name);
            }

            entity.Update(request.Input.Name, request.Input.Text, DateTime.UtcNow);

            try
            {
                await _store.SaveChangesAsync(cancellationToken);
            }
            catch (NameTakenException)
            {
                throw SavedQueryMapping.NameTaken(request.Input.Name);
            }
            return SavedQueryMapping.ToDto(entity);
        }
    }
}
