using MDBNavigator.Accounts.Demo;
using MDBNavigator.API.DTOs;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.Assistant;
using MDBNavigator.Workbench.Application.Assistant.AskAssistant;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MDBNavigator.API.Controllers
{
    // The AI assistant: writes, explains and fixes SQL, and explains a query's plan. Its answer is only text; nothing it proposes is run. Open to demo
    // guests too (they have a smaller daily allowance).
    public class AssistantController : BaseApiController
    {
        [HttpPost("{connectionId}")]
        [EnableRateLimiting(RateLimitPolicies.Assistant)]
        public async Task<IActionResult> Ask(string connectionId, [FromBody] AssistantRequest value,
            [FromServices] IQueryHandler<AskAssistantQuery, AssistantAnswerDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new AskAssistantQuery(SessionId, connectionId, value.Database, GuestSessions.IsGuest(User),
                value.Task, value.Question, value.Sql, value.Error, value.Plan), cancellationToken));
    }
}
