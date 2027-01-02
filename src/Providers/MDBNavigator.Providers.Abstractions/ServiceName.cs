namespace MDBNavigator.Providers.Abstractions
{
    // Oracle's connections name a service in DatabaseName (ServerTypes.DatabaseIsService). It goes into the provider's connect
    // descriptor, where a bracket could add another address, so only the characters a service name can have are let through.
    // Keep the characters and both messages in sync with savedConnectionForm.ts in the UI.
    public static class ServiceName
    {
        public const string Required = "Service name is required.";
        public const string Invalid = "The service name may contain only letters, digits, '.', '_', '-', '$' and '#'.";

        // Null when it fits the server type, which for every other type it always does; otherwise the message for the user.
        public static string? ProblemFor(ServerType serverType, string? databaseName)
            => !ServerTypes.DatabaseIsService(serverType) ? null
                : string.IsNullOrWhiteSpace(databaseName) ? Required
                : databaseName.Trim().All(IsAllowed) ? null
                : Invalid;

        private static bool IsAllowed(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '$' or '#';
    }
}
