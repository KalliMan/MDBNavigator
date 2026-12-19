using MDBNavigator.Connections.Domain;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Connections.Application.SavedConnections
{
    // Turns input into the entity's details and the entity into the DTO. Trimming and checking the values is the entity's job.
    public static class SavedConnectionMapping
    {
        public static ConflictException NameTaken(string name) => new($"A saved connection named \"{name.Trim()}\" already exists.");

        public static SavedConnectionDetails ToDetails(SavedConnectionInput input) => new(input.Name, input.ServerType,
            input.ServerName, input.Port, input.DatabaseName, input.UserName, input.Color, input.Encryption);

        // HasPassword: remembered and written with the current key. A value from another key is reported as none, the
        // same way connect treats it.
        public static SavedConnectionDto ToDto(SavedConnection c, ISavedPasswordProtector passwords) => new(c.Id, c.Name,
            ServerTypes.NameOf(c.ServerType), c.ServerName, c.Port, c.DatabaseName, c.UserName, c.Color,
            HasPassword: c.ProtectedPassword is { } p && passwords.IsCurrent(p),
            EncryptionModes.NameOf(c.EncryptionMode), c.TrustServerCertificate, c.HostNameInCertificate);
    }
}
