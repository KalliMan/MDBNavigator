namespace MDBNavigator.Workbench.Application.Activity
{
    // Done is false when the session had already ended, which is not an error.
    public class ActivityActionResultDto
    {
        public required bool Done { get; set; }
    }
}
