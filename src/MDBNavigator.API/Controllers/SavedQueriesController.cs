using MDBNavigator.API.DTOs;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.SavedQueries;
using MDBNavigator.Workbench.Application.SavedQueries.CreateSavedQuery;
using MDBNavigator.Workbench.Application.SavedQueries.DeleteSavedQuery;
using MDBNavigator.Workbench.Application.SavedQueries.GetSavedQueries;
using MDBNavigator.Workbench.Application.SavedQueries.GetSavedQuery;
using MDBNavigator.Workbench.Application.SavedQueries.UpdateSavedQuery;
using Microsoft.AspNetCore.Mvc;

namespace MDBNavigator.API.Controllers
{
    // The signed-in user's saved queries (with Auth:Mode None: the local user's). The owner always comes from
    // the session (UserId), never from the request.
    public class SavedQueriesController : BaseApiController
    {
        // The list carries only a preview of each text, so a long list stays small; GET {id} has the whole text.
        [HttpGet]
        public async Task<IActionResult> List(
            [FromServices] IQueryHandler<GetSavedQueriesQuery, IReadOnlyList<SavedQuerySummaryDto>> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetSavedQueriesQuery(UserId), cancellationToken));

        [HttpGet("{id:guid}")]
        public async Task<IActionResult> Get([FromRoute] Guid id,
            [FromServices] IQueryHandler<GetSavedQueryQuery, SavedQueryDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new GetSavedQueryQuery(UserId, id), cancellationToken));

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] SavedQueryRequest value,
            [FromServices] ICommandHandler<CreateSavedQueryCommand, SavedQueryDto> handler, CancellationToken cancellationToken)
        {
            var created = await handler.Handle(new CreateSavedQueryCommand(UserId, MapToInput(value)), cancellationToken);
            return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
        }

        [HttpPut("{id:guid}")]
        public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] SavedQueryRequest value,
            [FromServices] ICommandHandler<UpdateSavedQueryCommand, SavedQueryDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new UpdateSavedQueryCommand(UserId, id, MapToInput(value)), cancellationToken));

        [HttpDelete("{id:guid}")]
        public async Task<IActionResult> Delete([FromRoute] Guid id,
            [FromServices] ICommandHandler<DeleteSavedQueryCommand> handler, CancellationToken cancellationToken)
        {
            await handler.Handle(new DeleteSavedQueryCommand(UserId, id), cancellationToken);
            return NoContent();
        }

        private static SavedQueryInput MapToInput(SavedQueryRequest r) => new(r.Name, r.Text);
    }
}
