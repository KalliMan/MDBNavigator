using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Domain;

namespace MDBNavigator.Workbench.Application.SavedQueries.CreateSavedQuery
{
    public class CreateSavedQueryCommandHandler : ICommandHandler<CreateSavedQueryCommand, SavedQueryDto>
    {
        private readonly ISavedQueryStore _store;

        public CreateSavedQueryCommandHandler(ISavedQueryStore store)
        {
            _store = store;
        }

        public async Task<SavedQueryDto> Handle(CreateSavedQueryCommand request, CancellationToken cancellationToken)
        {
            if (await _store.CountAsync(request.UserId, cancellationToken) >= SavedQueryLimits.MaxPerUser)
            {
                throw new ConflictException($"You can keep up to {SavedQueryLimits.MaxPerUser} saved queries. Delete one to save another.");
            }

            // Checked here for a clear 409; the unique index on (owner, normalized name) is the backstop.
            if (await _store.NameExistsAsync(request.UserId, SavedQueryMapping.NormalizeName(request.Input.Name), null, cancellationToken))
            {
                throw new ConflictException($"A saved query named '{request.Input.Name.Trim()}' already exists.");
            }

            var now = DateTime.UtcNow;
            var entity = new SavedQuery
            {
                OwnerId = request.UserId,
                Name = string.Empty,
                NormalizedName = string.Empty,
                Text = string.Empty,
                CreatedAtUtc = now
            };
            SavedQueryMapping.Apply(request.Input, entity, now);

            await _store.AddAsync(entity, cancellationToken);
            return SavedQueryMapping.ToDto(entity);
        }
    }
}
