namespace MDBNavigator.Workbench.Application.Assistant
{
    public class AssistantAnswerDto
    {
        // Prose: the explanation, or the notes that come with SQL. May be "".
        public required string Text { get; init; }

        // The SQL the answer proposes; null for Explain and when the model gave none.
        public string? Sql { get; init; }

        // The Name of the provider that answered.
        public required string Provider { get; init; }

        // True when the schema sent was cut to MaxSchemaChars.
        public required bool SchemaTruncated { get; init; }
    }
}
