namespace MDBNavigator.Workbench.Application.Assistant
{
    // Kept in sync with mdb-navigator-ui/src/models/assistant/assistantLimits.ts.
    public static class AssistantLimits
    {
        // Write: the user's request.
        public const int QuestionMaxLength = 2_000;
        // Explain and Fix: the SQL.
        public const int SqlMaxLength = 20_000;
        // Fix: the database's error.
        public const int ErrorMaxLength = 4_000;
    }
}
