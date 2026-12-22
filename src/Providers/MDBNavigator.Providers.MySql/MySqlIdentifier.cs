namespace MDBNavigator.Providers.MySql
{
    // Names in generated SQL. Every name in a script passes through Quote, and everything from the server that goes into a
    // comment through InComment.
    internal static class MySqlIdentifier
    {
        // `name`, with a backtick inside doubled. Works in every sql_mode. Accepts every name the server does and keeps its
        // exact case, and makes SQL injection through object names impossible.
        internal static string Quote(string name) => "`" + name.Replace("`", "``") + "`";

        // For a name that comes with a request: an empty one is the caller's mistake (400 through the middleware).
        internal static string QuoteInput(string name, string paramName)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains('\0'))
            {
                throw new ArgumentException($"Invalid identifier value for '{paramName}'.", paramName);
            }
            return Quote(name);
        }

        // A name may hold a line break, which would end a -- comment and turn the rest of the name into SQL. Control
        // characters and Unicode's line separators become spaces.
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
