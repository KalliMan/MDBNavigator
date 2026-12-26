using MDBNavigator.Providers.Abstractions;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace MDBNavigator.Providers.MongoDb
{
    // The certificate check of SSL mode verify-full, the same for the first look at the server (MongoServerProbe) and for the driver's
    // connections (MongoClusters).
    internal static class MongoCertificateCheck
    {
        // Accepts any certificate when the mode doesn't check. Otherwise the exception reaches the caller of the handshake, and nothing
        // of the sign-in has been sent yet.
        internal static RemoteCertificateValidationCallback For(ConnectionSettings settings)
        {
            if (!settings.EffectiveEncryption.ChecksCertificate)
            {
                return (_, _, _, _) => true;
            }
            var name = ConnectionEncryption.CertificateNameOf(settings.ServerName);
            return (_, certificate, chain, errors) =>
                Problem(name, certificate as X509Certificate2, errors, chain?.ChainStatus.Select(status => status.Status) ?? []) is { } problem
                    ? throw problem
                    : true;
        }

        // Null for a certificate that is valid for the name. The connection goes to an address, and .NET compares the certificate with
        // that; so its own name result means nothing here: the name is always compared again, and SslPolicyErrors.None must never be
        // taken as a pass. The rest of its result counts.
        internal static ServerCertificateException? Problem(string name, X509Certificate2? certificate, SslPolicyErrors errors,
            IEnumerable<X509ChainStatusFlags> chainStatus)
        {
            var nameMismatch = certificate is not null && !IsFor(certificate, name);
            if (certificate is not null && !nameMismatch && (errors & ~SslPolicyErrors.RemoteCertificateNameMismatch) == SslPolicyErrors.None)
            {
                return null;
            }
            var problems = errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors)
                ? chainStatus.SelectMany(Flags).Select(flag => flag.ToString()).Distinct().ToList()
                : [];
            return ServerCertificateException.For(name, nameMismatch, problems, "To connect without the check, set SSL mode to \"require\".");
        }

        // As .NET compares a TLS host name: the certificate's DNS names (or its common name when it has none), or its IP
        // entries when the name is an address.
        private static bool IsFor(X509Certificate2 certificate, string name)
        {
            try
            {
                return certificate.MatchesHostname(name, allowWildcards: true, allowCommonName: true);
            }
            catch (ArgumentException)
            {
                // Not a host name at all, so no certificate is for it.
                return false;
            }
        }

        // A status entry is one flag, but a combined value would otherwise be named as a list ("A, B") and not match.
        private static IEnumerable<X509ChainStatusFlags> Flags(X509ChainStatusFlags status)
            => Enum.GetValues<X509ChainStatusFlags>().Where(flag => flag != X509ChainStatusFlags.NoError && (status & flag) == flag);
    }
}
