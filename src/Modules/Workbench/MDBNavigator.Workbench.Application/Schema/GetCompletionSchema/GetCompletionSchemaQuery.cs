using MDBNavigator.Connections.Contracts;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Schema.GetCompletionSchema
{
    public record GetCompletionSchemaQuery(string SessionId, string ConnectionId, string DatabaseName) : IQuery<CompletionSchemaDto>, IConnectionRequest;
}
