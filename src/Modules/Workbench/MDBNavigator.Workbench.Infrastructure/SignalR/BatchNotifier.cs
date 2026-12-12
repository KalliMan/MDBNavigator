using MDBNavigator.Workbench.Application.Queries;
using Microsoft.AspNetCore.SignalR;

namespace MDBNavigator.Workbench.Infrastructure.SignalR
{
    public class BatchNotifier : IBatchNotifier
    {
        private readonly IHubContext<BatchCommandResultHub> _hubContext;

        public BatchNotifier(IHubContext<BatchCommandResultHub> hubContext)
        {
            _hubContext = hubContext;
        }

        // Each session has its own hub group (see BatchCommandResultHub).
        public async Task SendStatementStarted(StatementStartedDto statement, string sessionId)
            => await _hubContext.Clients.Group(sessionId).SendAsync("StatementStarted", statement);

        public async Task SendStatementFinished(StatementFinishedDto statement, string sessionId)
            => await _hubContext.Clients.Group(sessionId).SendAsync("StatementFinished", statement);

        public async Task SendNotice(NoticeDto notice, string sessionId)
            => await _hubContext.Clients.Group(sessionId).SendAsync("Notice", notice);

        public async Task SendBatchCommandResult(DatabaseCommandBatchResultDto command, string sessionId)
            => await _hubContext.Clients.Group(sessionId).SendAsync("BatchCommandResult", command);

        public async Task SendCommandFinished(CommandFinishedDto result, string sessionId)
            => await _hubContext.Clients.Group(sessionId).SendAsync("CommandFinished", result);
    }
}
