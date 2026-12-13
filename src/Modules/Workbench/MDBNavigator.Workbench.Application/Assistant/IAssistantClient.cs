namespace MDBNavigator.Workbench.Application.Assistant
{
    public record AssistantCompletion(string Content, string Provider);

    public interface IAssistantClient
    {
        // At least one usable provider.
        bool IsEnabled { get; }

        // The names of the usable providers, in order (for the UI's notice).
        IReadOnlyList<string> ProviderNames { get; }

        // Tries the providers in order. AssistantUnavailableException when none answered.
        // The request's own cancellation passes through as OperationCanceledException.
        Task<AssistantCompletion> Complete(AssistantPrompt prompt, CancellationToken cancellationToken);
    }
}
