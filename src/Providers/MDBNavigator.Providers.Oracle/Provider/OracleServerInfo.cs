using System.Globalization;

namespace MDBNavigator.Providers.Oracle
{
    // The server's version, from the text the driver gives ("23.26.4.0.0"). Everything that depends on the version asks here;
    // nothing else compares versions (spec, decision 6).
    internal sealed record OracleServerInfo(int Major)
    {
        // Only the parsed number, never the server's own text, which a server can fill with anything.
        internal string ProductName => Major == 0 ? "Oracle Database" : $"Oracle Database {Major}";

        // What people know from newer servers or from other databases, and this version refuses. An unknown version counts as an old one.
        internal string? VersionNotes => Major >= 23 ? null
            : "This version has no BOOLEAN columns, no IF EXISTS and no IF NOT EXISTS, no SELECT without FROM (use FROM DUAL) and no VALUES with several rows"
                + (Major >= 21 ? "." : ", and no JSON type: JSON is kept in VARCHAR2, CLOB or BLOB columns.");

        internal static OracleServerInfo Parse(string? text)
            => new(int.TryParse((text ?? "").Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : 0);
    }
}
