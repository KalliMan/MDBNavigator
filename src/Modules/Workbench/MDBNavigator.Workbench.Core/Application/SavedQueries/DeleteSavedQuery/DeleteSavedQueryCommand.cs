using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.SavedQueries.DeleteSavedQuery
{
    public record DeleteSavedQueryCommand(string UserId, Guid Id) : ICommand;
}
