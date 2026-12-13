using MDBNavigator.Workbench.Application.TableCopy;
using Microsoft.AspNetCore.SignalR;

namespace MDBNavigator.Workbench.Infrastructure.SignalR
{
    // Sends to the tab's hub group, the same one the query results go to (see BatchCommandResultHub).
    public class TableCopyNotifier : ITableCopyNotifier
    {
        private readonly IHubContext<BatchCommandResultHub> _hubContext;

        public TableCopyNotifier(IHubContext<BatchCommandResultHub> hubContext)
        {
            _hubContext = hubContext;
        }

        public async Task SendProgress(TableCopyProgressDto progress, string sessionId)
            => await _hubContext.Clients.Group(sessionId).SendAsync("TableCopyProgress", progress);

        public async Task SendFinished(TableCopyFinishedDto finished, string sessionId)
            => await _hubContext.Clients.Group(sessionId).SendAsync("TableCopyFinished", finished);
    }
}
