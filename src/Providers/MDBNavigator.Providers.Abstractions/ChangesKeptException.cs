namespace MDBNavigator.Providers.Abstractions
{
    // A run that had to undo its changes (Explain Analyze, a table copy that failed) and may not have: something stayed, or
    // the server didn't confirm the rollback, or the commit; or, on MySQL and MariaDB, a stopped statement that the server didn't stop and
    // that may still be running (its connection was given up). The message is for the user, and they must see it in every
    // outcome, also after Stop or a run limit, so QueryExecution and TableCopyExecution catch this before they ask whether
    // the run was stopped. InnerException: what ended the run before that, if anything.
    public sealed class ChangesKeptException : InvalidScriptException
    {
        public ChangesKeptException(string message, Exception? inner) : base(message, inner) { }
    }
}
