using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.SqlClient;
using System.Net;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // What the connection string says for each encryption choice: encrypted always, the certificate checked against a name
    // only when asked, and the address still the only place to connect to.
    public class SqlServerEncryptionStringTests
    {
        private static readonly IPAddress Address = IPAddress.Parse("192.0.2.1");

        private static ConnectionSettings Settings(ConnectionEncryption? encryption, string serverName = "db.example.test") => new()
        {
            ServerType = ServerType.MSSQLServer,
            ServerName = serverName,
            Port = 1433,
            UserName = "app_user",
            Password = "secret",
            Encryption = encryption
        };

        private static SqlConnectionStringBuilder Parse(ConnectionSettings settings) => new(SqlServerClient.ConnectionString(settings, Address, "smoke"));

        [Fact]
        public void The_default_trusts_the_certificate_and_names_no_host()
        {
            var builder = Parse(Settings(null));

            Assert.Equal(SqlConnectionEncryptOption.Mandatory, builder.Encrypt);
            Assert.True(builder.TrustServerCertificate);
            Assert.Equal("", builder.HostNameInCertificate);
        }

        [Fact]
        public void Trusting_with_a_name_sets_no_name_because_nothing_is_compared()
        {
            var builder = Parse(Settings(ConnectionEncryption.Create(EncryptionMode.Mandatory, true, "other.example.test")));

            Assert.True(builder.TrustServerCertificate);
            Assert.Equal("", builder.HostNameInCertificate);
        }

        [Fact]
        public void Checking_compares_the_certificate_with_the_host()
        {
            var builder = Parse(Settings(ConnectionEncryption.Create(EncryptionMode.Mandatory, false, null)));

            Assert.Equal(SqlConnectionEncryptOption.Mandatory, builder.Encrypt);
            Assert.False(builder.TrustServerCertificate);
            Assert.Equal("db.example.test", builder.HostNameInCertificate);
        }

        [Fact]
        public void The_host_is_written_as_a_certificate_writes_it()
        {
            var builder = Parse(Settings(ConnectionEncryption.Create(EncryptionMode.Mandatory, false, null), " db.example.test. "));

            Assert.Equal("db.example.test", builder.HostNameInCertificate);
        }

        [Fact]
        public void A_certificate_name_replaces_the_host()
        {
            var builder = Parse(Settings(ConnectionEncryption.Create(EncryptionMode.Mandatory, false, "sql.example.test")));

            Assert.Equal("sql.example.test", builder.HostNameInCertificate);
        }

        [Fact]
        public void Strict_checks_with_the_host_or_the_certificate_name()
        {
            var host = Parse(Settings(ConnectionEncryption.Create(EncryptionMode.Strict, true, null)));
            var named = Parse(Settings(ConnectionEncryption.Create(EncryptionMode.Strict, false, "sql.example.test")));

            Assert.Equal(SqlConnectionEncryptOption.Strict, host.Encrypt);
            Assert.False(host.TrustServerCertificate);
            Assert.Equal("db.example.test", host.HostNameInCertificate);
            Assert.Equal("sql.example.test", named.HostNameInCertificate);
        }

        [Fact]
        public void The_data_source_stays_the_address_and_the_name_is_never_a_place_to_connect()
        {
            var builder = Parse(Settings(ConnectionEncryption.Create(EncryptionMode.Strict, false, "sql.example.test")));

            Assert.Equal("tcp:192.0.2.1,1433", builder.DataSource);
            Assert.DoesNotContain("db.example.test", builder.DataSource);
            Assert.DoesNotContain("sql.example.test", builder.DataSource);
        }
    }
}
