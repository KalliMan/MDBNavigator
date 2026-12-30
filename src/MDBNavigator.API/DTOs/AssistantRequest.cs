using MDBNavigator.Workbench.Application.Assistant;
using System.Text.Json.Serialization;

namespace MDBNavigator.API.DTOs
{
    // What to ask the AI assistant. Which of Question, Sql, Error and Plan are needed depends on the task (AskAssistantQueryValidator).
    public class AssistantRequest
    {
        public string Database { get; set; } = "";

        // "Write", "Explain", "Fix" or "ExplainPlan"; anything else is refused when the body is read.
        [JsonConverter(typeof(JsonStringEnumConverter<AssistantTask>))]
        public AssistantTask Task { get; set; }

        public string? Question { get; set; }
        public string? Sql { get; set; }
        public string? Error { get; set; }
        // The query plan as the UI writes it.
        public string? Plan { get; set; }
    }
}
