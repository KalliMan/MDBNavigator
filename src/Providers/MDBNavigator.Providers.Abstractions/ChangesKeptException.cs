namespace MDBNavigator.Providers.Abstractions
{
    // A run that had to undo its changes (Explain Analyze) and may not have: something stayed, or the server didn't confirm
    // the rollback. The message is for the user, and they must see it in every outcome, also after Stop or a run limit, so
    // QueryExecution catches this before it asks whether the run was stopped. InnerException: what ended the run before
    // that, if anything.
    public sealed class ChangesKeptException : InvalidScriptException
    {
        public ChangesKeptException(string message, Exception? inner) : base(message, inner) { }
    }
}
