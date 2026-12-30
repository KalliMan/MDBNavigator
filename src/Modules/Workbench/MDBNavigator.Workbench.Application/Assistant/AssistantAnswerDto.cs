using System.Text.Json.Serialization;

namespace MDBNavigator.Workbench.Application.Assistant
{
    public class AssistantAnswerDto
    {
        // Prose: the explanation, or the notes that come with SQL. May be "".
        public required string Text { get; init; }

        // The SQL the answer proposes; null for Explain and when the model gave none.
        public string? Sql { get; init; }

        // Why the proposed text can't run as it is, in a sentence; not in the answer when nothing speaks against it. Only from a database whose
        // commands the app reads itself (MongoDB): it looks at them before the user does.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Problem { get; init; }

        // The Name of the provider that answered.
        public required string Provider { get; init; }

        // True when the schema sent was cut to MaxSchemaChars.
        public required bool SchemaTruncated { get; init; }

        // The service stopped at the token limit, so the end of the answer is missing; not in the answer otherwise.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool CutOff { get; init; }
    }
}
