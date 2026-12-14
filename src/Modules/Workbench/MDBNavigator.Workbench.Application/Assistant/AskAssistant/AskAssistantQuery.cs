using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Assistant.AskAssistant
{
    // IsGuest comes from the controller (GuestSessions.IsGuest(User)): the Application layer knows no claims.
    // Question is used by Write; Sql by Explain and Fix; Error by Fix.
    public record AskAssistantQuery(string SessionId, string ConnectionId, string DatabaseName, bool IsGuest,
        AssistantTask Task, string? Question, string? Sql, string? Error) : IQuery<AssistantAnswerDto>;
}
