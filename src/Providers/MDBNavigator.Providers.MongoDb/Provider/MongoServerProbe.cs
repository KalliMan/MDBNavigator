using MDBNavigator.Providers.Abstractions;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace MDBNavigator.Providers.MongoDb
{
    // A first look at the server before the driver gets it: which of the checked addresses answers, and whether it speaks TLS.
    // MongoDB has no "is TLS there?" inside its protocol, as PostgreSQL and MySQL have: a connection starts with TLS or it doesn't,
    // and the driver is told which before it connects. The driver also tries a server that refuses it again and again until its time is
    // up, and then says only that it found none; here the user gets the reason at once.
    internal static class MongoServerProbe
    {
        // A name with more addresses than this is tried only as far: the dialog must not wait for minutes.
        internal const int MaxAddresses = 3;
        internal static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(5);
        internal static readonly TimeSpan TlsLimit = TimeSpan.FromSeconds(5);

        internal const string NoEncryption = "The server doesn't offer an encrypted connection, or it failed. "
            + "To connect to a server without encryption, set SSL mode to \"prefer\".";

        internal readonly record struct Found(IPAddress Address, bool Tls);

        internal static async Task<Found> FindAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, CancellationToken ct)
        {
            Exception? reason = null;
            foreach (var address in addresses.Take(MaxAddresses))
            {
                using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                var clock = Stopwatch.StartNew();
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    limit.CancelAfter(ConnectLimit);
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(address, settings.Port), limit.Token);
                    }
                    catch (SocketException ex)
                    {
                        // A new one: the message of the caught one names the address, which this app doesn't tell (ConnectionGuard).
                        reason = new SocketException((int)ex.SocketErrorCode);
                        continue;
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        reason = new TimeoutException("There was no answer in time.");
                        continue;
                    }
                }
                // On to the next address only when the network connection failed, never after the server answered.
                return new Found(address, await SpeaksTlsAsync(socket, address, settings, clock.Elapsed, ct));
            }
            throw Unreachable(settings, reason);
        }

        internal static MongoDatabaseException Unreachable(ConnectionSettings settings, Exception? reason)
            => new($"Failed to connect to {settings.ServerName.Trim()}:{settings.Port}", inner: reason);

        // With prefer, false means "connect without". A server without TLS closes the connection (MongoDB) or says nothing at all
        // (FerretDB), so there is a time limit, by how long the connection itself took: a handshake needs two or three times as long.
        // A server that is slower than that is then asked without TLS, and one that insists on it refuses.
        private static async Task<bool> SpeaksTlsAsync(Socket socket, IPAddress address, ConnectionSettings settings, TimeSpan connectTime, CancellationToken ct)
        {
            var preferred = settings.EffectiveEncryption.Mode == EncryptionMode.Prefer;
            var prefer = TimeSpan.FromSeconds(1) + 4 * connectTime;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(preferred && prefer < TlsLimit ? prefer : TlsLimit);
            await using var tls = new SslStream(new NetworkStream(socket, ownsSocket: false));
            try
            {
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    // As the driver does it, which knows only the address: a server that needs the host name (SNI) to answer, such as
                    // MongoDB Atlas, fails here as it would fail there.
                    TargetHost = address.ToString(),
                    EnabledSslProtocols = Protocols,
                    CertificateChainPolicy = ChainPolicy(),
                    RemoteCertificateValidationCallback = MongoCertificateCheck.For(settings)
                }, limit.Token);
                return true;
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                return preferred ? false : throw new MongoDatabaseException(NoEncryption);
            }
        }

        // A certificate can name an address from which its issuer's certificate may be fetched, and .NET would visit it, in every mode and
        // before the check below has its say: any address in this server's own network. So the server has to send the certificates between its
        // own and its authority's, which it should do anyway. The driver's handshake can't be told this (docs/security.md).
        // The revocation mode is set here because the one of the options doesn't count beside a policy, and a new policy asks online.
        internal static X509ChainPolicy ChainPolicy() => new()
        {
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.NoCheck,
            RevocationFlag = X509RevocationFlag.ExcludeRoot
        };

        // The driver's default, which it is given too.
        internal const SslProtocols Protocols = SslProtocols.Tls12 | SslProtocols.Tls13;
    }
}
