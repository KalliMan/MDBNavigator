using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Activity.TerminateSession
{
    // Ends a database session: its open transaction is rolled back and its connection is closed.
    // SessionKey is the session's own from the session list, for a server that has one (ServerSession.SessionKey).
    public record TerminateSessionCommand(string SessionId, string ConnectionId, int Pid, string? SessionKey) : ICommand<ActivityActionResultDto>;
}
