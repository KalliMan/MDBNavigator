using MDBNavigator.Connections.Contracts;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Schema.GetDiagram
{
    public record GetDiagramQuery(string SessionId, string ConnectionId, string DatabaseName) : IQuery<DatabaseDiagramDto>, IConnectionRequest;
}
