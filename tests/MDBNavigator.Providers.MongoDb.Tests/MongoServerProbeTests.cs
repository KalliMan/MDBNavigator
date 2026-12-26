using MDBNavigator.Providers.Abstractions;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The app's own TLS handshake, with certificates made here. A private authority in the app's folder is in tools/tls-check.
    public class MongoServerProbeTests
    {
        private const string Name = "db.example.test";

        // An authority, one between, and the server's own certificate, which says where the one between can be fetched.
        private sealed class Certificates : IDisposable
        {
            private static readonly DateTimeOffset From = DateTimeOffset.UtcNow.AddDays(-1);
            private static readonly DateTimeOffset To = DateTimeOffset.UtcNow.AddDays(1);

            public X509Certificate2 Root { get; }
            public X509Certificate2 Between { get; }
            public X509Certificate2 Server { get; }

            // The name of the one between is new each time: Windows remembers certificates it has seen, by name.
            public Certificates(string issuerUrl)
            {
                using var rootKey = RSA.Create(2048);
                Root = Request("Test root " + Guid.NewGuid(), rootKey, isAuthority: true).CreateSelfSigned(From, To);

                using var betweenKey = RSA.Create(2048);
                using var between = Request("Test between " + Guid.NewGuid(), betweenKey, isAuthority: true).Create(Root, From, To, [1]);
                Between = between.CopyWithPrivateKey(betweenKey);

                using var serverKey = RSA.Create(2048);
                var request = Request(Name, serverKey, isAuthority: false);
                var names = new SubjectAlternativeNameBuilder();
                names.AddDnsName(Name);
                request.CertificateExtensions.Add(names.Build());
                request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, [issuerUrl]));
                using var server = request.Create(Between, From, To, [2]);
                using var withKey = server.CopyWithPrivateKey(serverKey);
                // Windows' TLS takes no key that was only made in memory.
                Server = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
            }

            private static CertificateRequest Request(string name, RSA key, bool isAuthority)
            {
                var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(isAuthority, false, 0, true));
                return request;
            }

            public void Dispose()
            {
                Root.Dispose();
                Between.Dispose();
                Server.Dispose();
            }
        }

        private static ConnectionSettings Settings(int port, EncryptionMode mode) => new()
        {
            ServerType = ServerType.MongoDB, ServerName = Name, Port = port, UserName = "", Password = "",
            Encryption = ConnectionEncryption.Create(mode, true, null)
        };

        // The address is the certificate's own choice, so a server could have the app visit any address in its network.
        [Theory]
        [InlineData(EncryptionMode.Require)]
        [InlineData(EncryptionMode.VerifyFull)]
        public async Task The_address_in_a_certificate_is_not_visited(EncryptionMode mode)
        {
            using var issuer = new TcpListener(IPAddress.Loopback, 0);
            issuer.Start();
            var visit = issuer.AcceptTcpClientAsync();
            using var certificates = new Certificates($"http://127.0.0.1:{((IPEndPoint)issuer.LocalEndpoint).Port}/{Guid.NewGuid()}.cer");
            using var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            var serving = ServeAsync(server, certificates.Server);

            var probe = MongoServerProbe.FindAsync(Settings(((IPEndPoint)server.LocalEndpoint).Port, mode), [IPAddress.Loopback], CancellationToken.None).WaitAsync(MongoServerTesting.Limit);

            if (mode == EncryptionMode.Require)
            {
                Assert.True((await probe).Tls);
            }
            else
            {
                await Assert.ThrowsAsync<ServerCertificateException>(() => probe);
            }
            Assert.False(visit.IsCompleted);
            await serving.WaitAsync(MongoServerTesting.Limit);
            issuer.Stop();
            await Assert.ThrowsAnyAsync<Exception>(() => visit.WaitAsync(MongoServerTesting.Limit));
        }

        private static async Task ServeAsync(TcpListener listener, X509Certificate2 certificate)
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var tls = new SslStream(client.GetStream());
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    // Offline: only its own certificate is sent, and nothing is fetched on this side.
                    ServerCertificateContext = SslStreamCertificateContext.Create(certificate, null, offline: true)
                });
            }
            catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
            {
                // The app didn't like the certificate.
            }
        }

        [Fact]
        public void A_certificate_between_that_the_server_sends_is_used_and_a_missing_one_is_an_error()
        {
            using var certificates = new Certificates("http://127.0.0.1:9/none.cer");

            Assert.True(Verify(certificates, [certificates.Between]).IsWhole);
            var (isWhole, problems) = Verify(certificates, []);
            Assert.False(isWhole);
            Assert.Contains(X509ChainStatusFlags.PartialChain, problems);
        }

        // As .NET does it in a handshake: what the server sends is in ExtraStore.
        private static (bool IsWhole, List<X509ChainStatusFlags> Problems) Verify(Certificates certificates, X509Certificate2Collection sent)
        {
            var policy = MongoServerProbe.ChainPolicy();
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.CustomTrustStore.Add(certificates.Root);
            policy.ExtraStore.AddRange(sent);
            using var chain = new X509Chain { ChainPolicy = policy };
            return (chain.Build(certificates.Server), [.. chain.ChainStatus.Select(status => status.Status)]);
        }
    }
}
