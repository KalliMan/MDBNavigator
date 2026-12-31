using MDBNavigator.Providers.Abstractions;
using System.Net;

namespace MDBNavigator.Providers.Oracle
{
    // The text the driver connects by. The app always writes it whole: the driver also takes names that it looks up in files,
    // directories and cloud services, so nothing a user typed is ever a Data Source by itself.
    internal static class OracleConnectDescriptor
    {
        internal const int DefaultPort = 1521;

        // The addresses come from IConnectionGuard and are tried in their order. Two time limits: 10 seconds for an address that
        // doesn't answer, 15 for all of the sign-in there.
        internal static string For(IReadOnlyList<IPAddress> addresses, int port, string? serviceName, bool useTls)
        {
            if (ServiceName.ProblemFor(ServerType.Oracle, serviceName) is { } problem)
            {
                throw new ArgumentException(problem);
            }
            var protocol = useTls ? "TCPS" : "TCP";
            var list = string.Concat(addresses.Select(address => $"(ADDRESS=(PROTOCOL={protocol})(HOST={address})(PORT={(port > 0 ? port : DefaultPort)}))"));
            // The expected owner of the certificate isn't here but a property of the connection (OracleConnections): in this text a
            // quote or a bracket in it is a syntax error.
            var security = useTls ? "(SECURITY=(SSL_SERVER_DN_MATCH=YES))" : "";
            return "(DESCRIPTION=(CONNECT_TIMEOUT=15)(TRANSPORT_CONNECT_TIMEOUT=10)(RETRY_COUNT=0)"
                + $"(ADDRESS_LIST=(LOAD_BALANCE=OFF)(FAILOVER=ON){list})(CONNECT_DATA=(SERVICE_NAME={serviceName!.Trim()})){security})";
        }
    }
}
