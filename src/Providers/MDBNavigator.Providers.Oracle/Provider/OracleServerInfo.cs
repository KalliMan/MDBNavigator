using System.Globalization;

namespace MDBNavigator.Providers.Oracle
{
    // The server's version, from the text the driver gives ("23.26.4.0.0"). Everything that depends on the version asks here;
    // nothing else compares versions (spec, decision 6).
    internal sealed record OracleServerInfo(int Major)
    {
        // Only the parsed number, never the server's own text, which a server can fill with anything.
        internal string ProductName => Major == 0 ? "Oracle Database" : $"Oracle Database {Major}";

        internal static OracleServerInfo Parse(string? text)
            => new(int.TryParse((text ?? "").Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : 0);
    }
}
