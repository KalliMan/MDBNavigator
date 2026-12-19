using FluentValidation;
using MDBNavigator.Connections.Domain;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Connections.Application.SavedConnections.UpdateSavedConnection
{
    public class UpdateSavedConnectionCommandHandler : ICommandHandler<UpdateSavedConnectionCommand, SavedConnectionDto>
    {
        private readonly ISavedConnectionStore _store;
        private readonly ISavedPasswordProtector _passwords;

        public UpdateSavedConnectionCommandHandler(ISavedConnectionStore store, ISavedPasswordProtector passwords)
        {
            _store = store;
            _passwords = passwords;
        }

        public async Task<SavedConnectionDto> Handle(UpdateSavedConnectionCommand request, CancellationToken cancellationToken)
        {
            // Even with no password in the request: the UI never sends true without the key.
            if (request.Input.RememberPassword && !_passwords.Enabled)
            {
                throw new ValidationException(RememberedPassword.NotEnabledMessage);
            }

            var entity = await _store.FindAsync(request.UserId, request.Id, cancellationToken)
                ?? throw new ObjectNotFoundException("Saved connection not found.");

            // The connection may keep its own name (exceptId), so saving it unchanged is not a conflict.
            if (await _store.NameExistsAsync(request.UserId, SavedConnection.NormalizeName(request.Input.Name), request.Id, cancellationToken))
            {
                throw SavedConnectionMapping.NameTaken(request.Input.Name);
            }

            // Update forgets the remembered password itself when the server or login changes, or the encryption choice gets
            // weaker (SavedConnection.Update).
            var now = DateTime.UtcNow;
            entity.Update(SavedConnectionMapping.ToDetails(request.Input), now);

            if (!request.Input.RememberPassword)
            {
                entity.ForgetPassword(now);
            }
            else if (!string.IsNullOrEmpty(request.Input.Password))
            {
                entity.RememberPassword(_passwords.Protect(request.Input.Password, entity.Id, entity.OwnerId), now);
            }
            // else: kept as Update left it.

            try
            {
                await _store.SaveChangesAsync(cancellationToken);
            }
            catch (NameTakenException)
            {
                throw SavedConnectionMapping.NameTaken(request.Input.Name);
            }
            return SavedConnectionMapping.ToDto(entity, _passwords);
        }
    }
}
