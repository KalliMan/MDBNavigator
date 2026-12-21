using MDBNavigator.API.DTOs;
using MDBNavigator.API.Demo;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.Activity;
using MDBNavigator.Workbench.Application.Activity.CancelQuery;
using MDBNavigator.Workbench.Application.Activity.GetLocks;
using MDBNavigator.Workbench.Application.Activity.GetSessions;
using MDBNavigator.Workbench.Application.Activity.GetTableSizes;
using MDBNavigator.Workbench.Application.Activity.TerminateSession;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MDBNavigator.API.Controllers
{
    // What the server is doing, as the connection's own database user (the database decides what is visible and
    // allowed). Off for demo guests: they share one database role, so each would see the others' queries.
    [RefuseGuests]
    public class ServerActivityController : BaseApiController
    {
        [HttpGet("sessions/{connectionId}")]
        public async Task<IActionResult> Sessions(string connectionId,
            [FromServices] IQueryHandler<GetSessionsQuery, SessionsDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetSessionsQuery(SessionId, connectionId), cancellationToken));

        [HttpGet("locks/{connectionId}")]
        public async Task<IActionResult> Locks(string connectionId,
            [FromServices] IQueryHandler<GetLocksQuery, LocksDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetLocksQuery(SessionId, connectionId), cancellationToken));

        [HttpGet("tableSizes/{connectionId}")]
        public async Task<IActionResult> TableSizes(string connectionId, [FromQuery] string database,
            [FromServices] IQueryHandler<GetTableSizesQuery, TableSizesDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetTableSizesQuery(SessionId, connectionId, database), cancellationToken));

        // Done is false (still 200) when the session had already ended.
        [HttpPost("cancel/{connectionId}")]
        [EnableRateLimiting(RateLimitPolicies.Query)]
        public async Task<IActionResult> Cancel(string connectionId, [FromBody] ActivityActionRequest value,
            [FromServices] ICommandHandler<CancelQueryCommand, ActivityActionResultDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new CancelQueryCommand(SessionId, connectionId, value.Pid, value.SessionKey), cancellationToken));

        [HttpPost("terminate/{connectionId}")]
        [EnableRateLimiting(RateLimitPolicies.Query)]
        public async Task<IActionResult> Terminate(string connectionId, [FromBody] ActivityActionRequest value,
            [FromServices] ICommandHandler<TerminateSessionCommand, ActivityActionResultDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new TerminateSessionCommand(SessionId, connectionId, value.Pid, value.SessionKey), cancellationToken));
    }
}
