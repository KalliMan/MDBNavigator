namespace MDBNavigator.Providers.Sqlite
{
    // Names in generated SQL. Every name in a script passes through Quote, and everything from the file that goes into a comment
    // through InComment.
    internal static class SqliteIdentifier
    {
        // "name", with a quote inside doubled: the standard's way, and the only one of SQLite's four that takes every name. Keeps the
        // exact case, and makes SQL injection through object names impossible.
        internal static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

        // For a name that comes with a request: an empty one is the caller's mistake (400 through the middleware).
        internal static string QuoteInput(string name, string paramName)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains('\0'))
            {
                throw new ArgumentException($"Invalid identifier value for '{paramName}'.", paramName);
            }
            return Quote(name);
        }

        // A name may hold a line break, which would end a -- comment and turn the rest of the name into SQL. Control characters and
        // Unicode's line separators, where an editor may break a line, become spaces.
        internal static string InComment(string text)
            => string.Concat(text.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c)
                is System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator ? ' ' : c));
    }
}
