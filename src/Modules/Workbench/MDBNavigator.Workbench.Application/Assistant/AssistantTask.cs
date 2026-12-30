namespace MDBNavigator.Workbench.Application.Assistant
{
    // What the user asks the assistant for.
    public enum AssistantTask
    {
        // Turn a plain-language request into SQL.
        Write,
        // Describe a query in plain words.
        Explain,
        // Propose a corrected statement for a failed run.
        Fix,
        // Say what is slow in a query's plan, and what could help.
        ExplainPlan
    }
}
