using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Activity.CancelQuery
{
    // Cancels the query a database session is running: any session of the server, not only ones this app started (the
    // app's own run registry, Application/Queries/CancelQuery, is a different thing).
    // SessionKey is the session's own from the session list, for a server that has one (ServerSession.SessionKey).
    public record CancelQueryCommand(string SessionId, string ConnectionId, int Pid, string? SessionKey) : ICommand<ActivityActionResultDto>;
}
