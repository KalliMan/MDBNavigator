namespace MDBNavigator.Workbench.Application.Assistant
{
    // What goes to the model: the system and user messages.
    public record AssistantPrompt(string System, string User);
}
