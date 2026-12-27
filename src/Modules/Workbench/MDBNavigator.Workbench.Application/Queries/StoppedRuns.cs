namespace MDBNavigator.Workbench.Application.Queries
{
    // What a user reads who starts a run while a stopped one of theirs is still at work in its server (ICommandExecutionRegistry.EndingRuns).
    // "Stopped", not "you stopped": a run limit leaves a command behind too, for a second or so.
    public static class StoppedRuns
    {
        public const string StillEnding = "A stopped command of yours is still running on its server: FerretDB can't end one early. "
            + "It counts as running until it is over there. Try again in a moment.";
    }
}
