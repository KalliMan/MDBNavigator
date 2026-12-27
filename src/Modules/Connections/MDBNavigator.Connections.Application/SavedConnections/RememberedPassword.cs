namespace MDBNavigator.Connections.Application.SavedConnections
{
    // The messages for a remembered password that can't be used or kept, shared by the saved-connection handlers and connect/reconnect. The rule itself (which server and login it belongs to, and that the encryption isn't weaker) is SavedConnection.MayUsePassword.
    public static class RememberedPassword
    {
        public const string NotEnabledMessage = "Remembering passwords is not turned on for this server.";
        // The connect validator's wording, so the user sees one message whichever check caught it.
        public const string RequiredMessage = "Password is required.";
        // A server that is used without a sign-in (ServerTypes.SignInIsOptional).
        public const string NeedsUserMessage = "A password needs a user name.";
    }
}
