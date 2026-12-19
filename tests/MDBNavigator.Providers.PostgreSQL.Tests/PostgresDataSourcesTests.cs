using MDBNavigator.Providers.Abstractions;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    // The data sources and the certificate message. Building a data source opens nothing, so no server is needed; that a
    // real certificate is accepted or refused is checked with real servers (API tests, tools/tls-check).
    public class PostgresDataSourcesTests
    {
        // Another string for every test, so the data sources of the process-wide cache don't mix between them.
        private static string ConnectionString() => $"Host=10.0.0.1;Username=u;Password=p;Application Name={Guid.NewGuid()}";

        [Fact]
        public void The_same_string_name_and_check_share_a_data_source()
        {
            var connectionString = ConnectionString();

            Assert.Same(
                PostgresDataSources.For(connectionString, "db.example.com", true),
                PostgresDataSources.For(connectionString, "db.example.com", true));
        }

        [Fact]
        public void Another_name_gives_another_data_source_so_a_checked_connection_isnt_handed_to_another_name()
        {
            var connectionString = ConnectionString();

            Assert.NotSame(
                PostgresDataSources.For(connectionString, "db.example.com", true),
                PostgresDataSources.For(connectionString, "other.example.com", true));
        }

        [Fact]
        public void Checked_or_not_gives_another_data_source()
        {
            var connectionString = ConnectionString();

            Assert.NotSame(
                PostgresDataSources.For(connectionString, "db.example.com", true),
                PostgresDataSources.For(connectionString, "db.example.com", false));
        }

        [Fact]
        public void Another_connection_string_gives_another_data_source()
        {
            Assert.NotSame(
                PostgresDataSources.For(ConnectionString(), "db.example.com", false),
                PostgresDataSources.For(ConnectionString(), "db.example.com", false));
        }

        [Fact]
        public void The_name_is_compared_ignoring_case_blanks_and_a_trailing_dot()
        {
            var connectionString = ConnectionString();

            Assert.Same(
                PostgresDataSources.For(connectionString, "db.example.com", true),
                PostgresDataSources.For(connectionString, " DB.Example.com. ", true));
        }

        [Fact]
        public void A_wrong_name_is_a_mismatch_without_chain_problems()
        {
            var error = PostgresDataSources.CertificateError("db.example.com", SslPolicyErrors.RemoteCertificateNameMismatch, []);

            Assert.Equal("The server's certificate isn't for \"db.example.com\". To connect without the check, set SSL mode to \"require\".", error.Message);
        }

        [Fact]
        public void A_chain_error_names_the_problems_once_each_and_is_no_name_mismatch()
        {
            var error = PostgresDataSources.CertificateError(
                "db.example.com",
                SslPolicyErrors.RemoteCertificateChainErrors,
                [X509ChainStatusFlags.PartialChain, X509ChainStatusFlags.PartialChain, X509ChainStatusFlags.NoError]);

            Assert.Equal(
                "The server's certificate isn't from an authority this server trusts (PartialChain); an administrator can add the authority. To connect without the check, set SSL mode to \"require\".",
                error.Message);
        }

        [Fact]
        public void A_combined_status_is_split_into_its_flags()
        {
            var error = PostgresDataSources.CertificateError(
                "db.example.com",
                SslPolicyErrors.RemoteCertificateChainErrors,
                [X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.NotTimeValid]);

            Assert.Contains("has expired", error.Message);
            Assert.Contains("(UntrustedRoot)", error.Message);
        }

        [Fact]
        public void Both_a_wrong_name_and_a_chain_error_are_said()
        {
            var error = PostgresDataSources.CertificateError(
                "db.example.com",
                SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors,
                [X509ChainStatusFlags.PartialChain]);

            Assert.StartsWith("The server's certificate isn't for \"db.example.com\". The server's certificate isn't from an authority this server trusts (PartialChain)", error.Message);
        }

        [Fact]
        public void Chain_flags_are_ignored_when_the_chain_is_fine()
        {
            var error = PostgresDataSources.CertificateError("db.example.com", SslPolicyErrors.RemoteCertificateNameMismatch, [X509ChainStatusFlags.PartialChain]);

            Assert.DoesNotContain("authority", error.Message);
        }

        [Fact]
        public void No_certificate_at_all_says_so()
        {
            var error = PostgresDataSources.CertificateError("db.example.com", SslPolicyErrors.RemoteCertificateNotAvailable, []);

            Assert.StartsWith("The server sent no certificate that can be checked.", error.Message);
        }
    }
}
