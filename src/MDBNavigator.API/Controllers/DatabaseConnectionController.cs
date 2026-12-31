using MDBNavigator.Accounts.Demo;
using MDBNavigator.API.Captcha;
using MDBNavigator.API.Demo;
using MDBNavigator.API.DTOs;
using MDBNavigator.API.Errors;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.Connections.Application;
using MDBNavigator.Connections.Application.Connect;
using MDBNavigator.Connections.Application.Disconnect;
using MDBNavigator.Connections.Application.Reconnect;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.SharedKernel.Messaging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MDBNavigator.API.Controllers
{
    public class DatabaseConnectionController : BaseApiController
    {
        // The Captcha-Token header is needed only after repeated failed connects, when a CAPTCHA is configured;
        // without it the answer is 428 and the UI shows the CAPTCHA.
        [HttpPost("connect")]
        [EnableRateLimiting(RateLimitPolicies.Connect)]
        public async Task<IActionResult> Connect([FromBody] ConnectionSettingsQuery value,
            [FromHeader(Name = CaptchaEndpoints.TokenHeader)] string? captchaToken,
            [FromServices] ICommandHandler<ConnectCommand, ConnectedResultDto> handler, CancellationToken cancellationToken)
        {
            var settings = MapToSettings(value);
            return IsRefusedToGuest(settings) ? GuestRefused()
                : Ok(await handler.Handle(new ConnectCommand(SessionId, settings, captchaToken, value.SavedConnectionId), cancellationToken));
        }

        [HttpPost("reconnect/{connectionId}")]
        [EnableRateLimiting(RateLimitPolicies.Connect)]
        public async Task<IActionResult> Reconnect([FromRoute] string connectionId, [FromBody] ConnectionSettingsQuery value,
            [FromHeader(Name = CaptchaEndpoints.TokenHeader)] string? captchaToken,
            [FromServices] ICommandHandler<ReconnectCommand, ConnectedResultDto> handler, CancellationToken cancellationToken)
        {
            var settings = MapToSettings(value);
            return IsRefusedToGuest(settings) ? GuestRefused()
                : Ok(await handler.Handle(new ReconnectCommand(SessionId, connectionId, settings, captchaToken, value.SavedConnectionId), cancellationToken));
        }

        [HttpPost("disconnect/{connectionId}")]
        public async Task<IActionResult> Disconnect([FromRoute] string connectionId,
            [FromServices] ICommandHandler<DisconnectCommand> handler, CancellationToken cancellationToken)
        {
            await handler.Handle(new DisconnectCommand(SessionId, connectionId), cancellationToken);
            return Ok();
        }

        // The server's own files are for its users: a guest's query would run inside the app (docs/specs/sqlite.md, 2.13l). And the
        // demo has no Oracle: its server is too small for one, and no guest gets to somebody else's (docs/specs/oracle.md, decision 2).
        private bool IsRefusedToGuest(ConnectionSettings settings)
            => (settings.ServerType is ServerType.SQLite or ServerType.Oracle) && GuestSessions.IsGuest(User);

        private ObjectResult GuestRefused()
            => StatusCode(StatusCodes.Status403Forbidden, new ErrorResponse(StatusCodes.Status403Forbidden, RefuseGuestsAttribute.Message));

        // The UI sends the server type by name ("PostgreSQL", "MS SQL Server", "MySQL", "SQLite", "MongoDB", "Oracle"); an unknown name becomes
        // ServerType.None, which the connect validator rejects.
        private static ConnectionSettings MapToSettings(ConnectionSettingsQuery q)
        {
            var serverType = ServerTypes.TryParse(q.ServerType, out var parsed) ? parsed : ServerType.None;
            return new()
            {
                ServerType = serverType,
                ServerName = q.ServerName,
                Port = q.Port,
                UserName = q.UserName,
                DatabaseName = string.IsNullOrWhiteSpace(q.DatabaseName) ? null : q.DatabaseName.Trim(),
                Password = q.Password,
                Encryption = EncryptionRequest.ToEncryption(serverType, q.Encryption, q.TrustServerCertificate, q.HostNameInCertificate)
            };
        }
    }
}
