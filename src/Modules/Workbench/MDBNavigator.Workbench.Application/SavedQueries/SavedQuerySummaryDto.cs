namespace MDBNavigator.Workbench.Application.SavedQueries
{
    // The list: no full text, so a long list stays small. Preview is the text on one line, cut short; Length is the
    // whole text's length.
    public record SavedQuerySummaryDto(Guid Id, string Name, string Preview, int Length, DateTime UpdatedAtUtc);
}
