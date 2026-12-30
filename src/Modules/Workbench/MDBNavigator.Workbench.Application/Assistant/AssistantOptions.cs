namespace MDBNavigator.Workbench.Application.Assistant
{
    // The "Assistant" settings: the AI services the query bar's assistant talks to, and its daily allowances.
    public class AssistantOptions
    {
        public const string SectionName = "Assistant";

        // Tried in this order. The list is index-based in configuration (Assistant:Providers:0:Name...), so a secret or an
        // environment variable sets one provider by its position.
        public List<AssistantProviderOptions> Providers { get; set; } = [];

        // Per UTC day, counted in memory. 0 = no limit.
        public int RequestsPerDay { get; set; } = 100;
        public int RequestsPerUserPerDay { get; set; } = 30;
        // Per guest session: a demo guest is a new account each session.
        public int GuestRequestsPerDay { get; set; } = 10;

        // Per provider attempt.
        public int TimeoutSeconds { get; set; } = 60;

        // How much of the database's table and column names goes into a prompt (about 4 characters a token).
        public int MaxSchemaChars { get; set; } = 12000;

        // Sent as max_tokens. gpt-oss counts its reasoning in it, so it must leave room for the answer too.
        public int MaxAnswerTokens { get; set; } = 2000;

        // For a conversion (roadmap 2.12), whose answer is a whole procedure. As TimeoutSeconds and MaxAnswerTokens otherwise.
        public int ConvertTimeoutSeconds { get; set; } = 240;
        public int ConvertMaxAnswerTokens { get; set; } = 10000;

        // A provider counts when it has a Name, BaseUrl and Model. None: the assistant is off.
        public IReadOnlyList<AssistantProviderOptions> UsableProviders => Providers.Where(p =>
            !string.IsNullOrWhiteSpace(p.Name) && !string.IsNullOrWhiteSpace(p.BaseUrl) && !string.IsNullOrWhiteSpace(p.Model)).ToList();

        // Called at startup, so a typo stops the app with a message instead of failing on the first request.
        public void Validate()
        {
            foreach (var provider in UsableProviders)
            {
                if (!Uri.TryCreate(provider.BaseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    throw new InvalidOperationException(
                        $"Assistant provider \"{provider.Name}\": Assistant:Providers BaseUrl must be an absolute http or https URL (up to and including /v1).");
                }

                if (!string.IsNullOrEmpty(provider.ReasoningEffort) && provider.ReasoningEffort is not ("low" or "medium" or "high"))
                {
                    throw new InvalidOperationException(
                        $"Assistant provider \"{provider.Name}\": Assistant:Providers ReasoningEffort must be empty, low, medium or high.");
                }
            }

            if (TimeoutSeconds < 1)
            {
                throw new InvalidOperationException("Assistant:TimeoutSeconds must be at least 1.");
            }
            if (MaxSchemaChars < 1)
            {
                throw new InvalidOperationException("Assistant:MaxSchemaChars must be at least 1.");
            }
            if (MaxAnswerTokens < 1)
            {
                throw new InvalidOperationException("Assistant:MaxAnswerTokens must be at least 1.");
            }
            if (ConvertTimeoutSeconds < 1)
            {
                throw new InvalidOperationException("Assistant:ConvertTimeoutSeconds must be at least 1.");
            }
            if (ConvertMaxAnswerTokens < 1)
            {
                throw new InvalidOperationException("Assistant:ConvertMaxAnswerTokens must be at least 1.");
            }
            if (RequestsPerDay < 0)
            {
                throw new InvalidOperationException("Assistant:RequestsPerDay can't be negative (0 means no limit).");
            }
            if (RequestsPerUserPerDay < 0)
            {
                throw new InvalidOperationException("Assistant:RequestsPerUserPerDay can't be negative (0 means no limit).");
            }
            if (GuestRequestsPerDay < 0)
            {
                throw new InvalidOperationException("Assistant:GuestRequestsPerDay can't be negative (0 means no limit).");
            }
        }
    }

    public class AssistantProviderOptions
    {
        // Shown to users: the dialog says where their text goes.
        public string Name { get; set; } = "";

        // Up to and including /v1; the client appends /chat/completions. For Cloudflare it contains the account id,
        // so it is never logged.
        public string BaseUrl { get; set; } = "";

        public string Model { get; set; } = "";

        // A secret (user secrets or an environment variable). Optional: a local Ollama needs none.
        public string? ApiKey { get; set; }

        // "low", "medium" or "high", sent as reasoning_effort; not sent when empty.
        public string? ReasoningEffort { get; set; }
    }
}
