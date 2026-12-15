using MDBNavigator.API.Demo;
using MDBNavigator.API.DTOs;
using MDBNavigator.API.Filters;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.Queries.CancelQuery;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MDBNavigator.API.Controllers
{
    // Copy Table: starts a background copy of one table into another database, as the two connections' own database users.
    // Off for demo guests: the demo's database user can't create tables, and each refused write would count against the
    // guest.
    [RefuseGuests]
    public class TableCopyController : BaseApiController
    {
        // 202 at once; progress and the outcome arrive as hub messages (TableCopyProgress, TableCopyFinished).
        [HttpPost]
        [RunOnce]
        [EnableRateLimiting(RateLimitPolicies.Query)]
        public async Task<IActionResult> Start([FromBody] TableCopyRequest value,
            [FromServices] ICommandHandler<StartTableCopyCommand, CommandAcknowledgedDto> handler, CancellationToken cancellationToken)
            => Accepted(await handler.Handle(new StartTableCopyCommand(SessionId, value.CopyId,
                value.SourceConnectionId, value.SourceDatabase, value.SourceSchema, value.SourceTable,
                value.TargetConnectionId, value.TargetDatabase, value.TargetSchema, value.TargetTable, value.Mode), cancellationToken));

        // A copy is registered like a query run, so the same command stops it. The outcome is reported by the
        // TableCopyFinished hub message (status Cancelled).
        [HttpPost("cancel/{copyId}")]
        public async Task<IActionResult> Cancel(string copyId,
            [FromServices] ICommandHandler<CancelQueryCommand> handler, CancellationToken cancellationToken)
        {
            await handler.Handle(new CancelQueryCommand(SessionId, copyId), cancellationToken);
            return NoContent();
        }
    }
}
