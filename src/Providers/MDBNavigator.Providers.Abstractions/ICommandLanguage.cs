namespace MDBNavigator.Providers.Abstractions
{
    // For a database whose commands the app reads itself, instead of passing a text on to the server (MongoDB): what it takes, and whether it takes
    // this one. For the assistant. It needs no connection, so it may be used when its client is disposed.
    public interface ICommandLanguage
    {
        // For the prompt of a language model: what can be written here, in sentences.
        string Rules { get; }

        // Why a script wouldn't run, in a sentence for the user; null when nothing speaks against it. Nothing is sent to the server, which can still
        // refuse it.
        string? ProblemOf(string script);
    }
}
