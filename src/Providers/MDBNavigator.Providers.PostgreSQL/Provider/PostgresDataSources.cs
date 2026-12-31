using MDBNavigator.Providers.Abstractions;
using Npgsql;
using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace MDBNavigator.Providers.PostgreSQL
{
    // Where connections come from, and the certificate check of SSL mode verify-full.
    internal static class PostgresDataSources
    {
        // Npgsql's own pool is keyed by the connection string, which holds neither the name nor whether it was checked: a
        // connection checked for one name would be handed out for another name at the same address. So each combination has its
        // own data source, and with it its own pool. They live as long as the process, as Npgsql's own pools do.
        private static readonly ConcurrentDictionary<(string ConnectionString, string Name, bool Check), Lazy<NpgsqlDataSource>> Sources = new();

        // connectionString names the address to connect to; serverName is only the name the certificate is for (and the name
        // sent to the server, SNI). With checkCertificate false Npgsql's own callback stays, which accepts any certificate.
        internal static NpgsqlDataSource For(string connectionString, string serverName, bool checkCertificate)
        {
            var name = ConnectionEncryption.CertificateNameOf(serverName);
            var key = (connectionString, name.ToLowerInvariant(), checkCertificate);
            return Sources.GetOrAdd(key, _ => new Lazy<NpgsqlDataSource>(() => Build(connectionString, name, checkCertificate))).Value;
        }

        // Closes the idle connections of every pool, and marks those in use to be closed when they come back.
        internal static void ClearPools()
        {
            foreach (var source in Sources.Values)
            {
                if (source.IsValueCreated)
                {
                    source.Value.Clear();
                }
            }
        }

        private static NpgsqlDataSource Build(string connectionString, string name, bool checkCertificate)
        {
            var builder = new NpgsqlDataSourceBuilder(connectionString);
            builder.UseSslClientAuthenticationOptionsCallback(options =>
            {
                // .NET sends no name for an IP address, and hosts that pick the database by name need it.
                options.TargetHost = name;
                if (checkCertificate)
                {
                    // Npgsql's own VerifyFull would throw when the callback is replaced, and its error can't tell a wrong name
                    // from an unknown authority. So the mode is Require, and this refuses anything but a clean result. The
                    // exception reaches the caller as NpgsqlException.InnerException.
                    options.RemoteCertificateValidationCallback = (_, _, chain, errors) => errors == SslPolicyErrors.None
                        ? true
                        : throw CertificateError(name, errors, chain?.ChainStatus.Select(status => status.Status) ?? []);
                }
            });
            return builder.Build();
        }

        // The user's message for a refused certificate: a wrong name, and the chain's problems when the chain failed.
        internal static ServerCertificateException CertificateError(string name, SslPolicyErrors errors, IEnumerable<X509ChainStatusFlags> chainStatus)
        {
            var nameMismatch = errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch);
            var problems = errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors)
                ? chainStatus.SelectMany(Flags).Select(flag => flag.ToString()).Distinct().ToList()
                : [];
            return ServerCertificateException.For(name, nameMismatch, problems, "To connect without the check, set SSL mode to \"require\".");
        }

        // A status entry is one flag, but a combined value would otherwise be named as a list ("A, B") and not match.
        private static IEnumerable<X509ChainStatusFlags> Flags(X509ChainStatusFlags status)
            => Enum.GetValues<X509ChainStatusFlags>().Where(flag => flag != X509ChainStatusFlags.NoError && (status & flag) == flag);
    }
}
