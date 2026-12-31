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
    }
}
