namespace MDBNavigator.Workbench.Application.Queries
{
    public interface IBatchNotifier
    {
        // Sent before each statement of a script, so the client can say which one is running.
        Task SendStatementStarted(StatementStartedDto statement, string sessionId);

        // Sent after each statement that ran to its end (a failed one has none), before CommandFinished. Not for plan runs.
        Task SendStatementFinished(StatementFinishedDto statement, string sessionId);

        // Sent for what the database said while a statement ran, before CommandFinished. Not for plan runs.
        Task SendNotice(NoticeDto notice, string sessionId);

        Task SendBatchCommandResult(DatabaseCommandBatchResultDto command, string sessionId);

        // Sent exactly once per execution, after the last batch (or without any batch on failure).
        Task SendCommandFinished(CommandFinishedDto result, string sessionId);
    }
}
