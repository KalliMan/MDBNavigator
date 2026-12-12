using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.SavedQueries.UpdateSavedQuery
{
    public record UpdateSavedQueryCommand(string UserId, Guid Id, SavedQueryInput Input) : ICommand<SavedQueryDto>;
}
