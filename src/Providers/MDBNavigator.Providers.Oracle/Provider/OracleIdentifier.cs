namespace MDBNavigator.Providers.Oracle
{
    // Names in generated SQL. This class quotes, and nothing else does (spec, decision 16).
    internal static class OracleIdentifier
    {
        // "name" with its exact case. Oracle has no way to write a double quote inside a name, so one is refused, as is a NUL.
        internal static string Quote(string name)
            => name.Length == 0 || name.Contains('"') || name.Contains('\0')
                ? throw new ArgumentException("The name isn't one that Oracle can have.")
                : $"\"{name}\"";

        // As Oracle's users write it: FILM stays, "Film" and "ORDER" get quotes.
        internal static string Write(string name) => NeedsQuotes(name) ? Quote(name) : name;

        // For a name that comes with a request: an empty one is the caller's mistake (400 through the middleware).
        internal static string WriteInput(string name, string paramName)
            => string.IsNullOrWhiteSpace(name) ? throw new ArgumentException($"Invalid identifier value for '{paramName}'.", paramName) : Write(name);

        // ASCII only: Oracle also takes other letters without quotes, but which ones depends on the server's character set.
        internal static bool NeedsQuotes(string name)
            => name.Length == 0 || !char.IsAsciiLetterUpper(name[0])
                || !name.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '_' or '$' or '#')
                || OracleWords.NeedQuotes.Contains(name);

        // A name may hold a line break, which would end a -- comment and turn the rest of the name into SQL. Control characters and
        // Unicode's line separators become spaces.
        internal static string InComment(string text)
            => string.Create(text.Length, text, static (span, source) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = char.IsControl(source[i]) || source[i] is '\u2028' or '\u2029' ? ' ' : source[i];
                }
            });
    }
}
