using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;

namespace MDBNavigator.Providers.Oracle
{
    // What a failed connect says. The driver gives most network errors the same number (50201, "failed to connect or failed to
    // parse"), and the one that tells what happened to the innermost exception.
    internal static class OracleConnectErrors
    {
        internal const int EncryptionRefused = 12660;
        internal const int NoSchema = 1435;
        // The driver's "failed to connect or failed to parse", around nearly every network error.
        internal const int NotConnected = 50201;
        // The certificate's owner isn't the one the driver was given.
        internal const int OtherOwner = 29003;

        internal static int NumberOf(Exception exception)
        {
            var number = 0;
            for (Exception? current = exception; current is not null; current = current.InnerException)
            {
                // NetworkException is the driver's internal type; its Number is public.
                var own = current is OracleException oracle ? oracle.Number : current.GetType().GetProperty("Number")?.GetValue(current) as int?;
                number = own is > 0 ? own.Value : number;
            }
            return number;
        }

        // Null for an error whose own text is the best there is.
        internal static string? Describe(int number, ConnectionSettings settings) => number switch
        {
            1017 or 1005 => "The user name or the password is wrong.",
            12541 => $"Nothing listens on {settings.ServerName}:{Port(settings)}. Check the host and the port.",
            // Also what a port with another program on it gives. Neutral, since the driver has this number for more than one wait.
            50000 => $"{settings.ServerName}:{Port(settings)} didn't answer in time. Check the host and the port.",
            1045 => "This account may not sign in: it doesn't have the CREATE SESSION privilege.",
            12505 or 12514 or 12521 => $"The server has no service \"{settings.DatabaseName}\". Its administrator can list the names with \"lsnrctl services\".",
            12170 or 50232 => $"No answer from {settings.ServerName}:{Port(settings)}. Check the host and the port.",
            OtherOwner => "The server's certificate changed while connecting. Try again.",
            EncryptionRefused => "The server refuses Oracle's native encryption. To connect without it, set Encryption to \"Preferred\".",
            28000 => "The account is locked. An administrator can unlock it.",
            28001 => "The password has expired. Change it with one of Oracle's own tools, or ask an administrator, then connect again.",
            28009 => "SYS can sign in only as SYSDBA, which this app doesn't support. Use another account.",
            _ => null
        };

        // For a NotConnected with nothing better inside: another program answered, or a port that wants TLS.
        internal static string NoOracle(ConnectionSettings settings) => settings.EffectiveEncryption.ChecksCertificate
            ? $"{settings.ServerName}:{Port(settings)} ended the connection."
            : $"{settings.ServerName}:{Port(settings)} didn't answer as an Oracle server. Check the port: one for TLS, usually 2484, needs Encryption \"TLS, certificate checked\".";

        // Of the session itself, or of the network under it: a pooled connection whose server went away or whose session was ended.
        internal static bool IsLostConnection(int number)
            => number is 28 or 1012 or 1033 or 1089 or 1092 or 2396 or 2399 or 3113 or 3114 or 3135 or 12537 or 12547 or 12570 or 12571;

        private static int Port(ConnectionSettings settings) => settings.Port > 0 ? settings.Port : OracleConnectDescriptor.DefaultPort;
    }
}
