namespace MDBNavigator.Workbench.Application.Assistant
{
    // CutOff: the service stopped at the token limit, so the end of Content is missing. IsFinished: the service said that it was done.
    // Neither: it said nothing about it.
    public record AssistantCompletion(string Content, string Provider, bool CutOff = false, bool IsFinished = false);

    // For a request whose answer needs other limits than the settings' own (a conversion).
    public record AssistantCallLimits(int MaxAnswerTokens, int TimeoutSeconds);

    public interface IAssistantClient
    {
        // At least one usable provider.
        bool IsEnabled { get; }

        // The names of the usable providers, in order (for the UI's notice).
        IReadOnlyList<string> ProviderNames { get; }

        // Tries the providers in order. AssistantUnavailableException when none answered.
        // The request's own cancellation passes through as OperationCanceledException.
        // limits: null for the Assistant settings' own.
        Task<AssistantCompletion> Complete(AssistantPrompt prompt, CancellationToken cancellationToken, AssistantCallLimits? limits = null);
    }
}
