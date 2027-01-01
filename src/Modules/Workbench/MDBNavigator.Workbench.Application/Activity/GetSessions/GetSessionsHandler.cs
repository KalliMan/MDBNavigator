using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Activity.GetSessions
{
    public record GetSessionsQuery(string SessionId, string ConnectionId) : IQuery<SessionsDto>, IConnectionRequest
    {
        public string? DatabaseName => null;
    }

    public class GetSessionsHandler : ConnectionRequestHandler<GetSessionsQuery, SessionsDto>
    {
        public GetSessionsHandler(IDatabaseConnector connector) : base(connector) { }

        protected override async Task<SessionsDto> Handle(GetSessionsQuery request, IDatabaseClient database, CancellationToken cancellationToken)
        {
            var sessions = await database.Activity.GetSessions(cancellationToken);
            return new SessionsDto
            {
                ConnectionId = request.ConnectionId,
                DataSource = database.DataSource,
                Sessions = sessions.Sessions,
                MissingPermission = sessions.MissingPermission,
                Instance = sessions.Instance
            };
        }
    }
}
