namespace MDBNavigator.Workbench.Application.TableData
{
    // A change that failed is an answer, not an error: Applied is false, nothing was written, FailedChange is its 0-based
    // index in the list as it was sent (null when the commit itself failed, on a deferred constraint) and Error says why.
    public class ApplyTableChangesResultDto
    {
        public required bool Applied { get; set; }
        public required int RowsAffected { get; set; }
        public int? FailedChange { get; set; }
        public string? Error { get; set; }
    }
}
