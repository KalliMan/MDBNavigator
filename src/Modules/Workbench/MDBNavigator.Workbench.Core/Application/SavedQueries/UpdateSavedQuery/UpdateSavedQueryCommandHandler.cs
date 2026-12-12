using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;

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
            if (await _store.NameExistsAsync(request.UserId, SavedQueryMapping.NormalizeName(request.Input.Name), request.Id, cancellationToken))
            {
                throw new ConflictException($"A saved query named '{request.Input.Name.Trim()}' already exists.");
            }

            SavedQueryMapping.Apply(request.Input, entity, DateTime.UtcNow);

            await _store.SaveChangesAsync(cancellationToken);
            return SavedQueryMapping.ToDto(entity);
        }
    }
}
