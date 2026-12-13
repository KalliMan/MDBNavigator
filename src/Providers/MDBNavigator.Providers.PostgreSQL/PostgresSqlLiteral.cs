namespace MDBNavigator.Providers.PostgreSQL
{
    // Writes a value into SQL text. Used only for the review script of table edits, which is shown to the user or opened
    // as a script; Apply never puts a value into SQL text, it sends it as a parameter.
    internal static class PostgresSqlLiteral
    {
        // A string as a PostgreSQL literal, as quote_literal() writes it: null -> NULL; quotes doubled; a value with a
        // backslash becomes E'...' with its backslashes doubled, so it reads the same whatever standard_conforming_strings is.
        internal static string For(string? value)
        {
            if (value is null)
            {
                return "NULL";
            }

            var quoted = value.Replace("'", "''");
            return value.Contains('\\')
                ? "E'" + quoted.Replace("\\", "\\\\") + "'"
                : "'" + quoted + "'";
        }
    }
}
