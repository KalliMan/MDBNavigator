namespace MDBNavigator.Workbench.Application.SavedQueries
{
    // The whole text: returned when one query is opened, saved or changed.
    public record SavedQueryDto(Guid Id, string Name, string Text, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);
}
