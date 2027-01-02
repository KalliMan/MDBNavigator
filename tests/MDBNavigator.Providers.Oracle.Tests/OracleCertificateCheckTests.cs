using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // The app's own check before the driver's; mirrors MongoCertificateCheckTests. A real listener is in tools/tls-check.
    public class OracleCertificateCheckTests
    {
        private const string Advice = "To connect without the check, set Encryption to \"Required\" and use the port without TLS, usually 1521.";

        private static X509Certificate2 Certificate(string name)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=x", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(name);
            names.AddIpAddress(IPAddress.Parse("192.0.2.7"));
            request.CertificateExtensions.Add(names.Build());
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        }

        // A silent first address would otherwise cost 10 seconds on every request.
        [Fact]
        public async Task An_address_that_answered_before_is_used_without_trying_the_ones_in_front_of_it()
        {
            using var first = new TcpListener(IPAddress.Loopback, 0);
            first.Start();
            var port = ((IPEndPoint)first.LocalEndpoint).Port;
            OracleCertificateCheck.Remember("remembered.example.test", IPAddress.IPv6Loopback, port, "CN=remembered");

            var found = await OracleCertificateCheck.CheckAsync("remembered.example.test", [IPAddress.Loopback, IPAddress.IPv6Loopback], port,
                again: false, CancellationToken.None);

            Assert.Equal(IPAddress.IPv6Loopback, found.Address);
            Assert.Equal("CN=remembered", found.Owner);
            Assert.False(first.Pending());
        }

        [Fact]
        public void The_right_name_passes_although_the_address_does_not_match()
        {
            using var certificate = Certificate("db.example.test");

            Assert.Null(OracleCertificateCheck.Problem("DB.example.test", certificate, SslPolicyErrors.RemoteCertificateNameMismatch, []));
        }

        [Theory]
        // No error of .NET's: the address is in the certificate. The typed name still isn't.
        [InlineData("other.example.test")]
        [InlineData("not a host name")]
        public void Another_name_is_refused_although_NET_finds_nothing(string name)
        {
            using var certificate = Certificate("db.example.test");

            var problem = OracleCertificateCheck.Problem(name, certificate, SslPolicyErrors.None, []);

            Assert.Equal($"The server's certificate isn't for \"{name}\". {Advice}", problem?.Message);
        }

        [Fact]
        public void An_unknown_authority_is_refused()
        {
            using var certificate = Certificate("db.example.test");

            var problem = OracleCertificateCheck.Problem("db.example.test", certificate, SslPolicyErrors.RemoteCertificateChainErrors,
                [X509ChainStatusFlags.UntrustedRoot]);

            Assert.Contains("isn't from an authority this server trusts (UntrustedRoot)", problem?.Message);
        }

        [Fact]
        public void No_certificate_is_refused()
            => Assert.NotNull(OracleCertificateCheck.Problem("db.example.test", null, SslPolicyErrors.RemoteCertificateNotAvailable, []));
    }
}
