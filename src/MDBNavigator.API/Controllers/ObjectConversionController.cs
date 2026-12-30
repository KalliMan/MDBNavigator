using MDBNavigator.Accounts.Demo;
using MDBNavigator.API.Demo;
using MDBNavigator.API.DTOs;
using MDBNavigator.API.Filters;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.ObjectConversion;
using MDBNavigator.Workbench.Application.ObjectConversion.CheckConversion;
using MDBNavigator.Workbench.Application.ObjectConversion.ConvertObject;
using MDBNavigator.Workbench.Application.ObjectConversion.CreateObject;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MDBNavigator.API.Controllers
{
    // Convert to…: the AI assistant rewrites a procedure, function or view for another database type. Demo guests can't use it:
    // the demo's databases are read-only. [RefuseGuests] is on every action, so a new one needs it too.
    public class ObjectConversionController : BaseApiController
    {
        // What the target holds under the name, and whether the definition is long. Nothing is sent to the AI service.
        [HttpPost("check")]
        [RefuseGuests]
        [EnableRateLimiting(RateLimitPolicies.SchemaReads)]
        public async Task<IActionResult> Check([FromBody] ObjectConversionRequest value,
            [FromServices] IQueryHandler<CheckConversionQuery, ConversionCheckDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new CheckConversionQuery(SessionId,
                value.SourceConnectionId, value.SourceDatabase, value.SourceSchema, value.SourceName, value.Kind,
                value.TargetConnectionId, value.TargetDatabase, value.TargetSchema, value.TargetName), cancellationToken));

        // Sends the definition to the AI service. It costs one of the day's requests, so a repeated POST isn't run again.
        [HttpPost("convert")]
        [RefuseGuests]
        [RunOnce]
        [EnableRateLimiting(RateLimitPolicies.Assistant)]
        public async Task<IActionResult> Convert([FromBody] ConvertObjectRequest value,
            [FromServices] ICommandHandler<ConvertObjectCommand, ConversionDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new ConvertObjectCommand(SessionId, GuestSessions.IsGuest(User),
                value.SourceConnectionId, value.SourceDatabase, value.SourceSchema, value.SourceName, value.Kind,
                value.TargetConnectionId, value.TargetDatabase, value.TargetSchema, value.TargetName, value.Replace), cancellationToken));

        // Runs the reviewed statement on the target, as the connection's own database user. 200 also when the database refuses it, which
        // is part of the answer.
        [HttpPost("create")]
        [RefuseGuests]
        [RunOnce]
        [EnableRateLimiting(RateLimitPolicies.Query)]
        public async Task<IActionResult> Create([FromBody] CreateObjectRequest value,
            [FromServices] ICommandHandler<CreateObjectCommand, ObjectCreatedDto> handler, CancellationToken cancellationToken)
            => Ok(await handler.Handle(new CreateObjectCommand(SessionId, value.Kind,
                value.TargetConnectionId, value.TargetDatabase, value.TargetSchema, value.TargetName, value.Replace, value.Statement), cancellationToken));
    }
}
