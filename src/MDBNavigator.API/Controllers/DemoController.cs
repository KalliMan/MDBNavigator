using MDBNavigator.Accounts.Demo;
using MDBNavigator.API.Errors;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.Connections.Application;
using MDBNavigator.Connections.Application.Connect;
using MDBNavigator.Connections.Application.Reconnect;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Messaging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MDBNavigator.API.Controllers
{
    // A demo guest's connections to the sample databases: PostgreSQL, and MS SQL Server with sqlServer=true, when the
    // demo has one. The server fills in the settings itself (Demo:Connection, Demo:SqlServerConnection), so the
    // passwords never reach the browser and a guest can't point a connection elsewhere. The result names the
    // server, user and database, like any connect: the UI shows them. The rest of /api/demo is in Demo/DemoEndpoints.cs;
    // these are a controller because they need the browser tab's session, like every other connect.
    public class DemoController : BaseApiController
    {
        [HttpPost("connect")]
        [EnableRateLimiting(RateLimitPolicies.Connect)]
        public async Task<IActionResult> Connect([FromServices] DemoOptions demo,
            [FromServices] ICommandHandler<ConnectCommand, ConnectedResultDto> handler, CancellationToken cancellationToken,
            [FromQuery] bool sqlServer = false)
        {
            if (Refusal(demo, sqlServer) is { } refusal)
            {
                return refusal;
            }

            var result = await handler.Handle(new ConnectCommand(SessionId, DemoSettings(demo, sqlServer)), cancellationToken);
            // The UI's name for it, rather than "server:port".
            result.ConnectionName = Sample(demo, sqlServer).Name;
            return Ok(result);
        }

        // Opens the guest's connection again under the same id, after the server forgot it (the app restarted, which
        // every deploy and most weekly rebuilds do). The normal reconnect needs the password, which a guest never has;
        // this one fills it in like connect, so the browser can reconnect without asking. Keeping the id keeps the
        // guest's query tabs and tree attached to it. The server has forgotten which sample it was, so the browser says.
        [HttpPost("reconnect/{connectionId}")]
        [EnableRateLimiting(RateLimitPolicies.Connect)]
        public async Task<IActionResult> Reconnect([FromRoute] string connectionId, [FromServices] DemoOptions demo,
            [FromServices] ICommandHandler<ReconnectCommand, ConnectedResultDto> handler, CancellationToken cancellationToken,
            [FromQuery] bool sqlServer = false)
        {
            if (Refusal(demo, sqlServer) is { } refusal)
            {
                return refusal;
            }

            var result = await handler.Handle(new ReconnectCommand(SessionId, connectionId, DemoSettings(demo, sqlServer)), cancellationToken);
            result.ConnectionName = Sample(demo, sqlServer).Name;
            return Ok(result);
        }

        private IActionResult? Refusal(DemoOptions demo, bool sqlServer)
        {
            if (!demo.Enabled || (sqlServer && !demo.HasSqlServer))
            {
                return NotFound();
            }
            if (!GuestSessions.IsGuest(User))
            {
                return StatusCode(StatusCodes.Status403Forbidden,
                    new ErrorResponse(StatusCodes.Status403Forbidden, "Only demo sessions can open the demo connection."));
            }
            return null;
        }

        private static DemoConnectionOptions Sample(DemoOptions demo, bool sqlServer)
            => sqlServer ? demo.SqlServerConnection : demo.Connection;

        private static ConnectionSettings DemoSettings(DemoOptions demo, bool sqlServer)
        {
            var sample = Sample(demo, sqlServer);
            return new()
            {
                ServerType = sqlServer ? ServerType.MSSQLServer : ServerType.PostgreSQL,
                ServerName = sample.ServerName,
                Port = sample.Port,
                UserName = sample.UserName,
                Password = sample.Password,
                DatabaseName = sample.DatabaseName
            };
        }
    }
}
