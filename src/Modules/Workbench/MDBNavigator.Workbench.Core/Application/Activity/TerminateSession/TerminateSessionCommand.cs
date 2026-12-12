using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Activity.TerminateSession
{
    // Ends a database session: its open transaction is rolled back and its connection is closed.
    public record TerminateSessionCommand(string SessionId, string ConnectionId, int Pid) : ICommand<ActivityActionResultDto>;
}
