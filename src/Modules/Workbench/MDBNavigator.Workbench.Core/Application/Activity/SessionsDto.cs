using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Workbench.Application.Activity
{
    public class SessionsDto
    {
        public required string ConnectionId { get; set; }
        public required string DataSource { get; set; }
        public required IReadOnlyList<ServerSession> Sessions { get; set; }
    }
}
