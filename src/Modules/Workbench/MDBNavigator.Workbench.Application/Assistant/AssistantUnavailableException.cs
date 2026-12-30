namespace MDBNavigator.Workbench.Application.Assistant
{
    // No provider answered (all failed, timed out, or are waiting after a 429). Becomes 503.
    public class AssistantUnavailableException : Exception
    {
        public AssistantUnavailableException(bool timedOut = false)
            : base("The AI assistant isn't available right now. Please try again later.")
        {
            TimedOut = timedOut;
        }

        // The last provider that was asked didn't answer in time, so a caller can say that instead.
        public bool TimedOut { get; }
    }
}
