using MDBNavigator.Connections.Contracts;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Activity.TerminateSession
{
    public class TerminateSessionCommandHandler : ICommandHandler<TerminateSessionCommand, ActivityActionResultDto>
    {
        private readonly IDatabaseConnector _connector;

        public TerminateSessionCommandHandler(IDatabaseConnector connector)
        {
            _connector = connector;
        }

        public async Task<ActivityActionResultDto> Handle(TerminateSessionCommand request, CancellationToken cancellationToken)
        {
            await using var database = await _connector.OpenAsync(request.SessionId, request.ConnectionId, null, cancellationToken);
            return new ActivityActionResultDto { Done = await database.Activity.TerminateSession(request.Pid, request.SessionKey, cancellationToken) };
        }
    }
}
