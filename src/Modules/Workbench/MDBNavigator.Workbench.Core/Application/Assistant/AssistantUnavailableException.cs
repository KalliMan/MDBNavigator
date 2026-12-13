namespace MDBNavigator.Workbench.Application.Assistant
{
    // No provider answered (all failed, timed out, or are waiting after a 429). Becomes 503.
    public class AssistantUnavailableException : Exception
    {
        public AssistantUnavailableException()
            : base("The AI assistant isn't available right now. Please try again later.")
        {
        }
    }
}
