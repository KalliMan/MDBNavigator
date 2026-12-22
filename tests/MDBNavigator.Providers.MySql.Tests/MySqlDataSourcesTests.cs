using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MDBNavigator.Providers.MySql.Tests
{
    // The data sources and the certificate check. Building a data source opens nothing, so no server is needed; that a real
    // certificate is accepted or refused is checked with real servers (API tests, tools/tls-check).
    public class MySqlDataSourcesTests
    {
        private const SslPolicyErrors NameMismatch = SslPolicyErrors.RemoteCertificateNameMismatch;
        private const SslPolicyErrors ChainErrors = SslPolicyErrors.RemoteCertificateChainErrors;

        // Another string for every test, so the data sources of the process-wide cache don't mix between them.
        private static string ConnectionString() => $"Server=10.0.0.1;User ID=u;Password=p;Application Name={Guid.NewGuid()}";

        [Fact]
        public void The_same_string_name_and_check_share_a_data_source()
        {
            var connectionString = ConnectionString();

            Assert.Same(
                MySqlDataSources.For(connectionString, "db.example.com", true),
                MySqlDataSources.For(connectionString, "db.example.com", true));
        }

        [Fact]
        public void Another_name_gives_another_data_source_so_a_checked_connection_isnt_handed_to_another_name()
        {
            var connectionString = ConnectionString();

            Assert.NotSame(
                MySqlDataSources.For(connectionString, "db.example.com", true),
                MySqlDataSources.For(connectionString, "other.example.com", true));
        }

        [Fact]
        public void Checked_or_not_gives_another_data_source()
        {
            var connectionString = ConnectionString();

            Assert.NotSame(
                MySqlDataSources.For(connectionString, "db.example.com", true),
                MySqlDataSources.For(connectionString, "db.example.com", false));
        }

        [Fact]
        public void Another_connection_string_gives_another_data_source()
        {
            Assert.NotSame(
                MySqlDataSources.For(ConnectionString(), "db.example.com", false),
                MySqlDataSources.For(ConnectionString(), "db.example.com", false));
        }

        [Fact]
        public void The_name_is_compared_ignoring_case_blanks_and_a_trailing_dot()
        {
            var connectionString = ConnectionString();

            Assert.Same(
                MySqlDataSources.For(connectionString, "db.example.com", true),
                MySqlDataSources.For(connectionString, " DB.Example.com. ", true));
        }

        // The driver connects by address, so it usually reports a name mismatch: a certificate that is right for the name
        // must pass in spite of it.
        [Theory]
        [InlineData("db.example.com")]
        [InlineData("DB.Example.COM")]
        [InlineData("10.9.8.7")]
        public void A_certificate_for_the_name_or_address_passes_in_spite_of_the_drivers_name_mismatch(string name)
        {
            using var certificate = MakeCertificate("other", "db.example.com", "10.9.8.7");

            Assert.Null(MySqlDataSources.CertificateProblem(name, certificate, NameMismatch, []));
        }

        // The other way round: the driver connects by address, and a certificate with an IP entry for that address gives it no
        // error at all although the typed name is another. None is not a pass.
        [Fact]
        public void Another_name_is_refused_also_when_the_driver_reports_no_error_at_all()
        {
            using var certificate = MakeCertificate("other", "db.example.com", "10.9.8.7");

            var problem = MySqlDataSources.CertificateProblem("other.example.com", certificate, SslPolicyErrors.None, []);

            Assert.Equal("The server's certificate isn't for \"other.example.com\". To connect without the check, set SSL mode to \"REQUIRED\".", problem!.Message);
        }

        [Fact]
        public void A_certificate_with_only_a_common_name_passes_for_that_name()
        {
            using var certificate = MakeCertificate("cn.example.com", null, null);

            Assert.Null(MySqlDataSources.CertificateProblem("cn.example.com", certificate, NameMismatch, []));
        }

        [Fact]
        public void Another_name_is_refused_with_the_advice()
        {
            using var certificate = MakeCertificate("other", "db.example.com", "10.9.8.7");

            var problem = MySqlDataSources.CertificateProblem("other.example.com", certificate, NameMismatch, []);

            Assert.Equal("The server's certificate isn't for \"other.example.com\". To connect without the check, set SSL mode to \"REQUIRED\".", problem!.Message);
        }

        [Fact]
        public void A_name_that_cant_be_a_host_name_is_refused_the_same_way_not_with_an_exception()
        {
            using var certificate = MakeCertificate("other", "db.example.com", null);

            var problem = MySqlDataSources.CertificateProblem("bad name", certificate, NameMismatch, []);

            Assert.Equal("The server's certificate isn't for \"bad name\". To connect without the check, set SSL mode to \"REQUIRED\".", problem!.Message);
        }

        [Fact]
        public void The_right_name_with_an_untrusted_chain_is_refused_for_the_chain_only()
        {
            using var certificate = MakeCertificate("other", "db.example.com", null);

            var problem = MySqlDataSources.CertificateProblem("db.example.com", certificate, NameMismatch | ChainErrors, [X509ChainStatusFlags.UntrustedRoot]);

            Assert.Contains("isn't from an authority this server trusts (UntrustedRoot)", problem!.Message);
            Assert.DoesNotContain("isn't for", problem.Message);
        }

        [Fact]
        public void No_certificate_at_all_says_so()
        {
            var problem = MySqlDataSources.CertificateProblem("db.example.com", null, SslPolicyErrors.RemoteCertificateNotAvailable, []);

            Assert.StartsWith("The server sent no certificate that can be checked.", problem!.Message);
        }

        // The names go into the subject alternative names; with neither, the certificate has only its common name.
        private static X509Certificate2 MakeCertificate(string commonName, string? dnsName, string? address)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest($"CN={commonName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            if (dnsName is not null || address is not null)
            {
                var names = new SubjectAlternativeNameBuilder();
                if (dnsName is not null) names.AddDnsName(dnsName);
                if (address is not null) names.AddIpAddress(IPAddress.Parse(address));
                request.CertificateExtensions.Add(names.Build());
            }
            return request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        }
    }
}
