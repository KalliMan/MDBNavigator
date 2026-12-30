using MDBNavigator.SharedKernel.Messaging;

namespace MDBNavigator.Workbench.Application.Assistant.AskAssistant
{
    // IsGuest comes from the controller (GuestSessions.IsGuest(User)): the Application layer knows no claims.
    // Question is used by Write; Sql by Explain, Fix and ExplainPlan; Error by Fix; Plan by ExplainPlan.
    public record AskAssistantQuery(string SessionId, string ConnectionId, string DatabaseName, bool IsGuest,
        AssistantTask Task, string? Question, string? Sql, string? Error, string? Plan) : IQuery<AssistantAnswerDto>;
}
