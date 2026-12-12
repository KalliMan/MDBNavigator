using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.SavedQueries.CreateSavedQuery
{
    public record CreateSavedQueryCommand(string UserId, SavedQueryInput Input) : ICommand<SavedQueryDto>;
}
