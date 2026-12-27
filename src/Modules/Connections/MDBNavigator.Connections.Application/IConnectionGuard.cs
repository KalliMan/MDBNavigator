using MDBNavigator.Providers.Abstractions;
using System.Net;

namespace MDBNavigator.Connections.Application
{
    // Decides which database hosts the server may connect to (ConnectionGuard settings).
    public interface IConnectionGuard
    {
        // Resolves the host and checks every address it resolves to. Returns the addresses to connect to, or throws
        // ConnectionNotAllowedException. Providers connect to these addresses, never to the host name itself:
        // resolving the name again could give a different (unchecked) address.
        // The server type matters too: a mode can refuse a server type that may send the connection on to another
        // address, which this check never sees, or whose answers can bring the app down (MS SQL Server and MongoDB in
        // Public mode). That refusal comes before any lookup.
        Task<IReadOnlyList<IPAddress>> GetAllowedAddressesAsync(string host, ServerType serverType, CancellationToken ct = default);
    }
}
