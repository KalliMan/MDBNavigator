using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MDBNavigator.Providers.Oracle
{
    // What tells a session from another one under the same number (ServerSession.SessionKey): 16 hex digits of the server, then 16 of the session.
    // In two halves, so that the app can tell a session that has ended from a request that reached another instance of a cluster.
    internal static class OracleSessionKey
    {
        private const int HalfBytes = 8;

        // logon: the session's sign-in time, as text. server: OracleSession.Server.
        internal static string Of(int pid, long serial, string logon, string server)
            => Hash(server) + Hash(string.Create(CultureInfo.InvariantCulture, $"{pid}\n{serial}\n{logon}"));

        internal static bool IsOf(string key, string server) => key.StartsWith(Hash(server), StringComparison.Ordinal);

        private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, HalfBytes);
    }
}
