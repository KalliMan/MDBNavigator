using MDBNavigator.Providers.Abstractions;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The check of verify-full; mirrors MySqlDataSourcesTests. A real certificate with a private authority is in tools/tls-check.
    public class MongoCertificateCheckTests
    {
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

        [Fact]
        public void The_right_name_passes_although_the_address_does_not_match()
        {
            using var certificate = Certificate("db.example.test");

            Assert.Null(MongoCertificateCheck.Problem("DB.example.test", certificate, SslPolicyErrors.RemoteCertificateNameMismatch, []));
        }

        [Theory]
        // No error of .NET's: the address is in the certificate. The typed name still isn't.
        [InlineData("other.example.test")]
        [InlineData("not a host name")]
        public void Another_name_is_refused_although_NET_finds_nothing(string name)
        {
            using var certificate = Certificate("db.example.test");

            var problem = MongoCertificateCheck.Problem(name, certificate, SslPolicyErrors.None, []);

            Assert.Equal($"The server's certificate isn't for \"{name}\". To connect without the check, set SSL mode to \"require\".", problem?.Message);
        }

        [Fact]
        public void An_unknown_authority_is_refused()
        {
            using var certificate = Certificate("db.example.test");

            var problem = MongoCertificateCheck.Problem("db.example.test", certificate, SslPolicyErrors.RemoteCertificateChainErrors,
                [X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain]);

            Assert.Contains("isn't from an authority this server trusts (PartialChain, UntrustedRoot)", problem?.Message.Replace("UntrustedRoot, PartialChain", "PartialChain, UntrustedRoot"));
        }

        [Fact]
        public void No_certificate_is_refused()
            => Assert.NotNull(MongoCertificateCheck.Problem("db.example.test", null, SslPolicyErrors.RemoteCertificateNotAvailable, []));

        [Theory]
        [InlineData(EncryptionMode.Prefer)]
        [InlineData(EncryptionMode.Require)]
        public void The_other_modes_accept_anything(EncryptionMode mode)
        {
            var settings = new ConnectionSettings { ServerType = ServerType.MongoDB, ServerName = "db", UserName = "", Password = "", Encryption = ConnectionEncryption.Create(mode, true, null) };

            Assert.True(MongoCertificateCheck.For(settings)(this, null, null, SslPolicyErrors.RemoteCertificateNotAvailable));
        }
    }
}
