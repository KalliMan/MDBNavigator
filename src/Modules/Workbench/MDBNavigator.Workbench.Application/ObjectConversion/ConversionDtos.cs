namespace MDBNavigator.Workbench.Application.ObjectConversion
{
    public class ConversionCheckDto
    {
        // Why nothing can be made there under this name.
        public string? Problem { get; init; }
        // "table", "view", "procedure", "function"...; null when the name is free.
        public string? ExistingKind { get; init; }
        public string? WhyNotReplace { get; init; }
        public required bool MayBeCutOff { get; init; }
    }

    public class ConversionDto
    {
        // Null: converted. Otherwise why there is no script, in sentences for the user.
        public string? NotConverted { get; init; }
        // For Create; null when the app can't create it, and WhyNotCreate says why.
        public string? Statement { get; init; }
        public string? WhyNotCreate { get; init; }
        // For the editor and the review; null only with NotConverted.
        public string? Script { get; init; }
        public IReadOnlyList<ConversionCheck> Checks { get; init; } = [];
        public string? Provider { get; init; }
        public bool SchemaTruncated { get; init; }
    }

    public class ObjectCreatedDto
    {
        // "Created" (also when only the DROP of the old object failed: Note says so), "Failed", or "Unknown": the server didn't answer
        // in time or the connection broke.
        public required string Status { get; init; }
        public string? Error { get; init; }
        public string? Note { get; init; }
        // The old object is gone and couldn't be made again: its definition, for the editor.
        public string? OldDefinition { get; init; }
    }

    // Kind: "Missing" (the app: not in the target), "Changed" (the app: another kind of object), "Check" (the AI service).
    public sealed record ConversionCheck(string Kind, string Text);
}
