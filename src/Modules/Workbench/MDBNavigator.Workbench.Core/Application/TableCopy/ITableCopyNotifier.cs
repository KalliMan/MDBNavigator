namespace MDBNavigator.Workbench.Application.TableCopy
{
    public interface ITableCopyNotifier
    {
        Task SendProgress(TableCopyProgressDto progress, string sessionId);

        // Exactly once per copy, last.
        Task SendFinished(TableCopyFinishedDto finished, string sessionId);
    }
}
