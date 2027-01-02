using MDBNavigator.Providers.Abstractions;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace MDBNavigator.Providers.Oracle
{
    // The certificate check of verify-full. The driver connects to an address and can't compare the certificate with the host's name,
    // only with an owner it is given. So the app first opens a TLS connection of its own to the same address, checks the certificate
    // and the name there, and reads the owner; the driver then accepts only that owner, and checks the authority itself.
    internal static class OracleCertificateCheck
    {
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
        // Every request opens a connection, and most of them come from the pool. Longer would let a certificate that was replaced
        // or has expired count for longer; an owner that changed is noticed at once (the driver refuses it, see OracleConnections).
        private static readonly TimeSpan Remembered = TimeSpan.FromMinutes(5);
        private static readonly ConcurrentDictionary<(string Name, IPAddress Address, int Port), (string Owner, DateTime Until)> Owners = new();

        internal sealed record Checked(IPAddress Address, string Owner);

        // The first address that answers. ServerCertificateException when its certificate isn't good: the next address isn't tried
        // then, as with the other servers.
        internal static async Task<Checked> CheckAsync(string serverName, IReadOnlyList<IPAddress> addresses, int port, bool again, CancellationToken ct)
        {
            var name = ConnectionEncryption.CertificateNameOf(serverName);
            // An address that answered before comes first, so that a silent one in front of it isn't waited for on every request.
            if (!again)
            {
                foreach (var address in addresses)
                {
                    if (Owners.TryGetValue((name.ToLowerInvariant(), address, port), out var known) && known.Until > DateTime.UtcNow)
                    {
                        return new(address, known.Owner);
                    }
                }
            }
            Exception? failure = null;
            foreach (var address in addresses)
            {
                try
                {
                    var owner = await OwnerAsync(name, address, port, ct);
                    Remember(name, address, port, owner);
                    return new(address, owner);
                }
                catch (Exception ex) when (ex is SocketException or TimeoutException)
                {
                    failure = ex;
                }
            }
            throw failure is null ? new ArgumentException("No address to connect to.") : new OracleDatabaseException(
                $"No answer from {serverName}:{port}. Check the host and the port. With a checked certificate the port is usually 2484.", 12170);
        }

        internal static void Remember(string name, IPAddress address, int port, string owner)
            => Owners[(name.ToLowerInvariant(), address, port)] = (owner, DateTime.UtcNow + Remembered);

        private static async Task<string> OwnerAsync(string name, IPAddress address, int port, CancellationToken ct)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(ConnectTimeout);
            ServerCertificateException? problem = null;
            string? owner = null;
            try
            {
                using var socket = new TcpClient(address.AddressFamily);
                await socket.ConnectAsync(address, port, limit.Token);
                using var tls = new SslStream(socket.GetStream(), leaveInnerStreamOpen: false, (_, certificate, chain, errors) =>
                {
                    problem = Problem(name, certificate as X509Certificate2, errors, chain?.ChainStatus.Select(status => status.Status) ?? []);
                    // As the driver wants it: the most specific part first, with .NET's quotes.
                    owner = certificate?.Subject;
                    return problem is null;
                });
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = name }, limit.Token);
            }
            catch (Exception) when (problem is not null)
            {
                throw problem;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException();
            }
            catch (Exception ex) when (ex is AuthenticationException or IOException)
            {
                throw new OracleDatabaseException($"{name}:{port} doesn't answer with TLS. With a checked certificate the port is usually 2484.", 0);
            }
            return string.IsNullOrEmpty(owner)
                ? throw new ServerCertificateException("The server's certificate names no owner, which this check needs. " + Advice)
                : owner;
        }

        private const string Advice = "To connect without the check, set Encryption to \"Required\" and use the port without TLS, usually 1521.";

        // Null for a certificate that is valid for the name. The name is compared here and not taken from .NET's result: see
        // MongoCertificateCheck, which this mirrors.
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
            return ServerCertificateException.For(name, nameMismatch, problems, Advice);
        }

        private static bool IsFor(X509Certificate2 certificate, string name)
        {
            try
            {
                return certificate.MatchesHostname(name, allowWildcards: true, allowCommonName: true);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private static IEnumerable<X509ChainStatusFlags> Flags(X509ChainStatusFlags status)
            => Enum.GetValues<X509ChainStatusFlags>().Where(flag => flag != X509ChainStatusFlags.NoError && (status & flag) == flag);
    }
}
