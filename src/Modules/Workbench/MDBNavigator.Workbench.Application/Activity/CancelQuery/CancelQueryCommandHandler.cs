using MDBNavigator.Connections.Contracts;
using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Activity.CancelQuery
{
    public class CancelQueryCommandHandler : ICommandHandler<CancelQueryCommand, ActivityActionResultDto>
    {
        private readonly IDatabaseConnector _connector;

        public CancelQueryCommandHandler(IDatabaseConnector connector)
        {
            _connector = connector;
        }

        public async Task<ActivityActionResultDto> Handle(CancelQueryCommand request, CancellationToken cancellationToken)
        {
            await using var database = await _connector.OpenAsync(request.SessionId, request.ConnectionId, null, cancellationToken);
            return new ActivityActionResultDto { Done = await database.Activity.CancelQuery(request.Pid, request.SessionKey, cancellationToken) };
        }
    }
}
