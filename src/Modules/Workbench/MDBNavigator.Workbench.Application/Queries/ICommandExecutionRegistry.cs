namespace MDBNavigator.Workbench.Application.Queries
{
    // Tracks running streamed queries (by execution id, unique per run) so they can be cancelled
    // by the user or when their connection is disconnected.
    public interface ICommandExecutionRegistry
    {
        // Null when the user (all their browser tabs) already has maxPerUser runs registered; 0 means no limit.
        // A run counts from here until Complete, so runs still waiting for a worker count too. A run that is over while its server still works
        // on it counts too (Complete).
        CancellationTokenSource? TryRegister(string sessionId, string connectionId, string executionId, int maxPerUser);

        // The same, for a run that uses several connections (a table copy): closing any of them cancels it.
        CancellationTokenSource? TryRegister(string sessionId, IReadOnlyCollection<string> connectionIds, string executionId, int maxPerUser);

        void Cancel(string sessionId, string executionId);

        void CancelAllForConnection(string sessionId, string connectionId);

        // Every running query of the user, in all their browser tabs. Returns how many were cancelled.
        int CancelAllForUser(string userId);

        // Removes the run if it is still the registered one, then disposes its token source.
        // serverWork: what the run's server still does although the run is over (IQueryRunner.ServerWork). Until it ends the run keeps its
        // place in the user's count, but it can't be cancelled any more and isn't found under its id.
        void Complete(string sessionId, string executionId, CancellationTokenSource cts, Task? serverWork = null);

        // How many of the user's places are taken by runs that are over while their server works on.
        int EndingRuns(string sessionId);
    }
}
