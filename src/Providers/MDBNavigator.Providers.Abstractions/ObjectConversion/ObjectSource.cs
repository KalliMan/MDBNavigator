namespace MDBNavigator.Providers.Abstractions.ObjectConversion
{
    // Text: the definition for the AI service, without the app's own comments and without a DEFINER. Null: WhyNot says why, in a sentence
    // for the user that names the object.
    // Facts: what the text doesn't say and changes its meaning, in sentences for the prompt (an sql_mode, QUOTED_IDENTIFIER OFF).
    public sealed record ObjectSource(string? Text, string? WhyNot, IReadOnlyList<string> Facts)
    {
        public static ObjectSource Of(string text, params string[] facts) => new(text, null, facts);

        public static ObjectSource NotRead(string why) => new(null, why, []);
    }
}
