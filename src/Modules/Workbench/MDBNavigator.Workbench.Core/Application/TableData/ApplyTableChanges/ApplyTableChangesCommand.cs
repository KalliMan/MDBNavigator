using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.TableData.ApplyTableChanges
{
    // Runs the changes in one transaction. The values are the user's data: they must not be logged.
    public record ApplyTableChangesCommand(string SessionId, string ConnectionId, string DatabaseName, string Schema, string Table,
        IReadOnlyList<TableChangeInput> Changes) : ICommand<ApplyTableChangesResultDto>;
}
