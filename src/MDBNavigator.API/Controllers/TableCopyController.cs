using MDBNavigator.API.Demo;
using MDBNavigator.API.DTOs;
using MDBNavigator.API.Filters;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.Queries.CancelQuery;
using MDBNavigator.Workbench.Application.TableCopy;
using MDBNavigator.Workbench.Application.TableCopy.CheckTableReplace;
using MDBNavigator.Workbench.Application.TableCopy.ReviewTableCopy;
using MDBNavigator.Workbench.Application.TableCopy.ReviewTableCopyBatch;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopyBatch;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MDBNavigator.API.Controllers
{
    // Copy Table and Copy Tables: starts a background copy of one table or of several into another database, as the two connections'
    // own database users, and says beforehand what a copy to another database type would do.
    // A demo guest gets the review of one table, which only reads, and not the copy: the demo's database user can't create tables,
    // and each refused write would count against the guest. The review of several isn't for guests either, because it leads to
    // nothing they can use. [RefuseGuests] is on every other action, so a new one needs it too.
    public class TableCopyController : BaseApiController
    {
        // 202 at once; progress and the outcome arrive as hub messages (TableCopyProgress, TableCopyFinished).
        [HttpPost]
        [RefuseGuests]
        [RunOnce]
        [EnableRateLimiting(RateLimitPolicies.Query)]
        public async Task<IActionResult> Start([FromBody] TableCopyRequest value,
            [FromServices] ICommandHandler<StartTableCopyCommand, CommandAcknowledgedDto> handler, CancellationToken cancellationToken)
            => Accepted(await handler.Handle(new StartTableCopyCommand(SessionId, value.CopyId,
                value.SourceConnectionId, value.SourceDatabase, value.SourceSchema, value.SourceTable,
                value.TargetConnectionId, value.TargetDatabase, value.TargetSchema, value.TargetTable, value.Mode), cancellationToken));

        // What a copy to another database type would do: read from both catalogs, and nothing is written. 200 also when something blocks
        // the copy, which is part of the answer. The copy never takes a review back: it works everything out again.
        // Demo guests may use it, as they may use Import CSV's script.
        [HttpPost("review")]
        [EnableRateLimiting(RateLimitPolicies.Query)]
        public async Task<IActionResult> Review([FromBody] TableCopyReviewRequest value,
            [FromServices] IQueryHandler<ReviewTableCopyQuery, TableCopyReviewDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new ReviewTableCopyQuery(SessionId,
                value.SourceConnectionId, value.SourceDatabase, value.SourceSchema, value.SourceTable,
                value.TargetConnectionId, value.TargetDatabase, value.TargetSchema, value.TargetTable, value.Mode), cancellationToken));

        // Several tables, one after another, as one job. 202 at once; progress and the outcomes arrive as hub messages
        // (TableCopyBatchProgress, TableCopyBatchTableFinished, TableCopyBatchFinished).
        [HttpPost("batch")]
        [RefuseGuests]
        [RunOnce]
        [EnableRateLimiting(RateLimitPolicies.Query)]
        public async Task<IActionResult> StartBatch([FromBody] TableCopyBatchRequest value,
            [FromServices] ICommandHandler<StartTableCopyBatchCommand, CommandAcknowledgedDto> handler, CancellationToken cancellationToken)
            => Accepted(await handler.Handle(new StartTableCopyBatchCommand(SessionId, value.CopyId,
                value.SourceConnectionId, value.SourceDatabase, value.SourceSchema,
                value.TargetConnectionId, value.TargetDatabase, value.TargetSchema, value.Tables, value.Mode), cancellationToken));

        // Whether the target's foreign keys allow the rows of these tables to be replaced; asked before the user is asked to confirm.
        // 200 also when they don't, which is the answer. It writes nothing, and the copy doesn't take it back: it checks again.
        // Always answers for a replace, whatever the body's mode says.
        [HttpPost("batch/check")]
        [RefuseGuests]
        [EnableRateLimiting(RateLimitPolicies.Query)]
        public async Task<IActionResult> CheckReplace([FromBody] TableCopyBatchReviewRequest value,
            [FromServices] IQueryHandler<CheckTableReplaceQuery, TableReplaceCheckDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new CheckTableReplaceQuery(SessionId,
                value.SourceConnectionId, value.SourceDatabase, value.SourceSchema,
                value.TargetConnectionId, value.TargetDatabase, value.TargetSchema, value.Tables), cancellationToken));

        // The review of several tables. It can answer with the first ones only, so that it ends before a browser gives up: the
        // caller asks again for the rest.
        [HttpPost("batch/review")]
        [RefuseGuests]
        [EnableRateLimiting(RateLimitPolicies.Query)]
        public async Task<IActionResult> ReviewBatch([FromBody] TableCopyBatchReviewRequest value,
            [FromServices] IQueryHandler<ReviewTableCopyBatchQuery, TableCopyBatchReviewDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new ReviewTableCopyBatchQuery(SessionId,
                value.SourceConnectionId, value.SourceDatabase, value.SourceSchema,
                value.TargetConnectionId, value.TargetDatabase, value.TargetSchema, value.Tables, value.Mode), cancellationToken));

        // A copy, of one table or several, is registered like a query run, so the same command stops it. The outcome is reported
        // by the TableCopyFinished or TableCopyBatchFinished hub message (status Cancelled).
        [HttpPost("cancel/{copyId}")]
        [RefuseGuests]
        public async Task<IActionResult> Cancel(string copyId,
            [FromServices] ICommandHandler<CancelQueryCommand> handler, CancellationToken cancellationToken)
        {
            await handler.Handle(new CancelQueryCommand(SessionId, copyId), cancellationToken);
            return NoContent();
        }
    }
}
