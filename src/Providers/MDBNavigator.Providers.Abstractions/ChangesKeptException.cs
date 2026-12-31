namespace MDBNavigator.Providers.Abstractions
{
    // A run that had to undo its changes (Explain Analyze, a table copy that failed) and may not have: something stayed, or
    // the server didn't confirm the rollback, or the commit; or a stopped statement that didn't stop and may still be running: on MySQL
    // and MariaDB (its connection was given up) and on SQLite (inside one long call of a function, or still preparing), and on
    // Oracle (its connection was given up, or it didn't confirm a commit). The message is for the user, and they must see it in every
    // outcome, also after Stop or a run limit, so QueryExecution and TableCopyExecution catch this before they ask whether
    // the run was stopped. InnerException: what ended the run before that, if anything.
    public sealed class ChangesKeptException : InvalidScriptException
    {
        public ChangesKeptException(string message, Exception? inner) : base(message, inner) { }
    }
}
