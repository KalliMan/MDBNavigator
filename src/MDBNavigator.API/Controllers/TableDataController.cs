using MDBNavigator.API.DTOs;
using MDBNavigator.API.Demo;
using MDBNavigator.API.Filters;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.TableData;
using MDBNavigator.Workbench.Application.TableData.ApplyTableChanges;
using MDBNavigator.Workbench.Application.TableData.GetTableChangesScript;
using MDBNavigator.Workbench.Application.TableData.GetTableRows;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MDBNavigator.API.Controllers
{
    // Edit Data: a table's rows, the statements of a set of changes, and applying them, as the connection's own database
    // user (the database decides what is allowed). All three are POSTs so that filter text and values never appear in a
    // URL or a request log. Off for demo guests: the demo's database user can't write, and each refused write would count
    // against the guest.
    [RefuseGuests]
    [EnableRateLimiting(RateLimitPolicies.Query)]
    public class TableDataController : BaseApiController
    {
        [HttpPost("rows/{connectionId}")]
        public async Task<IActionResult> Rows(string connectionId, [FromBody] TableRowsRequest value,
            [FromServices] IQueryHandler<GetTableRowsQuery, TableDataDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetTableRowsQuery(SessionId, connectionId, value.Database, value.Schema, value.Table, value.Filter), cancellationToken));

        [HttpPost("script/{connectionId}")]
        public async Task<IActionResult> Script(string connectionId, [FromBody] TableChangesRequest value,
            [FromServices] IQueryHandler<GetTableChangesScriptQuery, TableChangesScriptDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetTableChangesScriptQuery(SessionId, connectionId, value.Database, value.Schema, value.Table,
                value.Changes.Select(c => c.ToInput()).ToList()), cancellationToken));

        // 200 also when a change failed (Applied is false): the tab shows which one. 400 or 404 for a request that can't
        // be done as asked.
        [HttpPost("apply/{connectionId}")]
        [RunOnce]
        public async Task<IActionResult> Apply(string connectionId, [FromBody] TableChangesRequest value,
            [FromServices] ICommandHandler<ApplyTableChangesCommand, ApplyTableChangesResultDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new ApplyTableChangesCommand(SessionId, connectionId, value.Database, value.Schema, value.Table,
                value.Changes.Select(c => c.ToInput()).ToList()), cancellationToken));
    }
}
