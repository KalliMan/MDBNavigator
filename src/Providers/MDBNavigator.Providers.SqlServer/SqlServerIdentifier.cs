namespace MDBNavigator.Providers.SqlServer
{
    // Names in generated T-SQL.
    internal static class SqlServerIdentifier
    {
        // [name], with a ] inside doubled. For names read from the catalog, which are valid by definition. Accepts every
        // name SQL Server does and keeps its exact case, and makes SQL injection through object names impossible.
        internal static string Quote(string name) => "[" + name.Replace("]", "]]") + "]";

        internal static string Qualified(string schema, string name) => $"{Quote(schema)}.{Quote(name)}";

        // For a name that comes with a request: an empty one is the caller's mistake (400 through the middleware).
        internal static string QuoteInput(string name, string paramName)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains('\0'))
            {
                throw new ArgumentException($"Invalid identifier value for '{paramName}'.", paramName);
            }
            return Quote(name);
        }

        // A name may hold a line break, which would end a -- comment and turn the rest of the name into SQL. Everything
        // that goes into a comment passes through here: control characters and Unicode's line separators become spaces.
        internal static string InComment(string text)
            => string.Create(text.Length, text, static (span, source) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = char.IsControl(source[i]) || source[i] is (char)0x2028 or (char)0x2029 ? ' ' : source[i];
                }
            });
    }
}
