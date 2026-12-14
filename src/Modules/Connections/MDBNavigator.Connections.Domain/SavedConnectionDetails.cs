using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Connections.Domain
{
    // What the user controls on a saved connection, as entered: SavedConnection trims and checks it. The password is not
    // part of it: the entity only ever gets it encrypted (RememberPassword).
    public record SavedConnectionDetails(string Name, ServerType ServerType, string ServerName, int Port,
        string? DatabaseName, string UserName, string? Color);
}
