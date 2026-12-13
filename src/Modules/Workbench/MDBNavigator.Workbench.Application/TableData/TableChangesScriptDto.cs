namespace MDBNavigator.Workbench.Application.TableData
{
    // The statements an apply would run, as one script the user can read or open in a query tab.
    public class TableChangesScriptDto
    {
        public required string Script { get; set; }
    }
}
