using MDBNavigator.Providers.Abstractions;
using MySqlConnector;
using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace MDBNavigator.Providers.MySql
{
    // Where connections come from, and the certificate check of SSL mode VERIFY_IDENTITY (verify-full).
    internal static class MySqlDataSources
    {
        // The driver's own pool is keyed by the connection string, which holds neither the name nor whether it was checked: a
        // connection checked for one name would be handed out for another name at the same address. So each combination has its
        // own data source, and with it its own pool. They live as long as the process, as the driver's own pools do.
        private static readonly ConcurrentDictionary<(string ConnectionString, string Name, bool Check), Lazy<MySqlDataSource>> Sources = new();

        // connectionString names the addresses to connect to; serverName is only the name the certificate is for. With
        // checkCertificate false the driver's own callback stays, which accepts any certificate.
        internal static MySqlDataSource For(string connectionString, string serverName, bool checkCertificate)
        {
            var name = ConnectionEncryption.CertificateNameOf(serverName);
            var key = (connectionString, name.ToLowerInvariant(), checkCertificate);
            return Sources.GetOrAdd(key, _ => new Lazy<MySqlDataSource>(() => Build(connectionString, name, checkCertificate))).Value;
        }

        private static MySqlDataSource Build(string connectionString, string name, bool checkCertificate)
        {
            var builder = new MySqlDataSourceBuilder(connectionString);
            if (checkCertificate)
            {
                // The exception reaches the caller of OpenAsync as it is, and nothing of the password has been sent yet.
                builder.UseRemoteCertificateValidationCallback((_, certificate, chain, errors) =>
                    CertificateProblem(name, certificate as X509Certificate2, errors, chain?.ChainStatus.Select(status => status.Status) ?? []) is { } problem
                        ? throw problem
                        : true);
            }
            return builder.Build();
        }

        // Null for a certificate that is valid for the name. The driver connects by address and compares the certificate with
        // that, so it usually reports a name mismatch for a certificate that is right for the typed name, and no mismatch for one
        // that has an IP entry for the address but isn't for the typed name. Its own name result therefore means nothing here:
        // the name is always compared again, and SslPolicyErrors.None must never be taken as a pass. The rest of its result counts.
        internal static ServerCertificateException? CertificateProblem(string name, X509Certificate2? certificate, SslPolicyErrors errors,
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
            return ServerCertificateException.For(name, nameMismatch, problems, "To connect without the check, set SSL mode to \"REQUIRED\".");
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
