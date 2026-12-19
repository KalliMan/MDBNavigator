using MDBNavigator.Providers.Abstractions;
using System.Security.Authentication;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.SqlServer
{
    // SqlClient's error for a refused certificate: a SqlException whose inner AuthenticationException says why in text only
    // ("Certificate name mismatch. ...", "Certificate failed chain validation. ... [Status: PartialChain]"). Only these two
    // are read; any other text goes to the user as the driver wrote it.
    internal static partial class SqlServerCertificateError
    {
        // SqlClient adds these next to the real problem, and nobody can act on them.
        private static readonly string[] IgnoredStatuses = ["RevocationStatusUnknown", "OfflineRevocation"];

        [GeneratedRegex(@"\[Status: (\w+)\]")]
        private static partial Regex StatusPattern();

        // Null: another error, or a text this doesn't know; the driver's own message then reaches the user.
        internal static ServerCertificateException? From(Exception? innerException, ConnectionSettings settings)
        {
            var encryption = settings.EffectiveEncryption;
            if (!encryption.ChecksCertificate || innerException is not AuthenticationException)
            {
                return null;
            }

            var text = innerException.Message;
            var nameMismatch = text.Contains("name mismatch", StringComparison.OrdinalIgnoreCase);
            var problems = StatusPattern().Matches(text)
                .Select(match => match.Groups[1].Value)
                .Where(status => !IgnoredStatuses.Contains(status))
                .Distinct()
                .ToList();
            if (!nameMismatch && problems.Count == 0)
            {
                return null;
            }

            var advice = encryption.Mode == EncryptionMode.Strict
                ? "Strict always checks it; to connect without the check, choose Mandatory."
                : "To connect without the check, tick \"Trust server certificate\".";
            if (nameMismatch)
            {
                advice = "If the certificate is right, enter its name in \"Certificate name\". " + advice;
            }
            var expectedName = encryption.HostNameInCertificate ?? ConnectionEncryption.CertificateNameOf(settings.ServerName);
            return ServerCertificateException.For(expectedName, nameMismatch, problems, advice);
        }
    }
}
