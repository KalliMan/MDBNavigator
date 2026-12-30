namespace MDBNavigator.Workbench.Application.TableCopy
{
    public interface ITableCopyNotifier
    {
        Task SendProgress(TableCopyProgressDto progress, string sessionId);

        // Exactly once per copy, last.
        Task SendFinished(TableCopyFinishedDto finished, string sessionId);

        // The three of a batch, which never sends the two above.
        Task SendBatchProgress(TableCopyBatchProgressDto progress, string sessionId);

        // Once per table that was tried.
        Task SendBatchTableFinished(TableCopyBatchTableFinishedDto finished, string sessionId);

        // Exactly once per batch, last.
        Task SendBatchFinished(TableCopyBatchFinishedDto finished, string sessionId);
    }
}
