using MDBNavigator.Providers.Abstractions;
using System.Security.Authentication;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // SqlClient 8.0.0 says why it refused a certificate only in the text of the inner exception; these are its real texts.
    public class SqlServerCertificateErrorTests
    {
        private const string ChainText = "Certificate failed chain validation. Error(s): 'unable to get local issuer certificate, [Status: PartialChain]\n'.";
        private const string NameText = "Certificate name mismatch. The provided 'DataSource' or 'HostNameInCertificate' does not match the name in the certificate.";

        private static ConnectionSettings Settings(ConnectionEncryption? encryption, string serverName = "db.example.test") => new()
        {
            ServerType = ServerType.MSSQLServer,
            ServerName = serverName,
            UserName = "u",
            Password = "p",
            Encryption = encryption
        };

        private static readonly ConnectionEncryption Checking = ConnectionEncryption.Create(EncryptionMode.Mandatory, false, null);

        [Fact]
        public void An_unknown_authority_is_read_from_the_chain_status()
        {
            var error = SqlServerCertificateError.From(new AuthenticationException(ChainText), Settings(Checking));

            Assert.NotNull(error);
            Assert.Equal(
                "The server's certificate isn't from an authority this server trusts (PartialChain); an administrator can add the authority. To connect without the check, tick \"Trust server certificate\".",
                error.Message);
        }

        [Fact]
        public void A_wrong_name_names_the_host_that_was_expected()
        {
            var error = SqlServerCertificateError.From(new AuthenticationException(NameText), Settings(Checking));

            Assert.NotNull(error);
            Assert.Equal(
                "The server's certificate isn't for \"db.example.test\". If the certificate is right, enter its name in \"Certificate name\". To connect without the check, tick \"Trust server certificate\".",
                error.Message);
        }

        [Fact]
        public void The_expected_name_is_the_certificate_name_when_there_is_one()
        {
            var settings = Settings(ConnectionEncryption.Create(EncryptionMode.Mandatory, false, "sql.example.test"));

            var error = SqlServerCertificateError.From(new AuthenticationException(NameText), settings);

            Assert.NotNull(error);
            Assert.Contains("isn't for \"sql.example.test\"", error.Message);
        }

        [Fact]
        public void Strict_advises_choosing_mandatory()
        {
            var settings = Settings(ConnectionEncryption.Create(EncryptionMode.Strict, false, null));

            var chain = SqlServerCertificateError.From(new AuthenticationException(ChainText), settings);
            var name = SqlServerCertificateError.From(new AuthenticationException(NameText), settings);

            Assert.NotNull(chain);
            Assert.NotNull(name);
            Assert.EndsWith(" Strict always checks it; to connect without the check, choose Mandatory.", chain.Message);
            Assert.EndsWith("If the certificate is right, enter its name in \"Certificate name\". Strict always checks it; to connect without the check, choose Mandatory.", name.Message);
        }

        [Fact]
        public void Both_problems_in_one_text_are_both_said()
        {
            var error = SqlServerCertificateError.From(new AuthenticationException(NameText + " " + ChainText), Settings(Checking));

            Assert.NotNull(error);
            Assert.StartsWith("The server's certificate isn't for \"db.example.test\". The server's certificate isn't from an authority this server trusts (PartialChain)", error.Message);
        }

        [Fact]
        public void The_revocation_statuses_Windows_adds_are_left_out()
        {
            var text = "Certificate failed chain validation. Error(s): 'unable to get local issuer certificate, [Status: PartialChain]\n"
                + "revocation status unknown, [Status: RevocationStatusUnknown]\nthe revocation function was unable to check revocation because the revocation server was offline, [Status: OfflineRevocation]\n'.";

            var error = SqlServerCertificateError.From(new AuthenticationException(text), Settings(Checking));

            Assert.NotNull(error);
            Assert.Contains("(PartialChain)", error.Message);
            Assert.DoesNotContain("Revocation", error.Message);
        }

        [Fact]
        public void Only_a_revocation_status_is_not_something_to_say()
        {
            var text = "Certificate failed chain validation. Error(s): '[Status: RevocationStatusUnknown]'.";

            Assert.Null(SqlServerCertificateError.From(new AuthenticationException(text), Settings(Checking)));
        }

        [Fact]
        public void Nothing_is_said_when_the_certificate_isnt_checked()
        {
            Assert.Null(SqlServerCertificateError.From(new AuthenticationException(ChainText), Settings(null)));
        }

        [Fact]
        public void An_unknown_text_or_another_exception_is_left_to_the_driver()
        {
            Assert.Null(SqlServerCertificateError.From(new AuthenticationException("The remote certificate is invalid."), Settings(Checking)));
            Assert.Null(SqlServerCertificateError.From(new InvalidOperationException(NameText), Settings(Checking)));
            Assert.Null(SqlServerCertificateError.From(null, Settings(Checking)));
        }
    }
}
