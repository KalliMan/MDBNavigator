using MDBNavigator.Providers.Abstractions;
using MySqlConnector;
using System.Net;
using System.Security.Authentication;

namespace MDBNavigator.Providers.MySql.Tests
{
    // The connection string and the sign-in messages. Opening a connection needs a server (API tests).
    public class MySqlClientTests
    {
        private static readonly IPAddress[] Loopback = [IPAddress.IPv6Loopback, IPAddress.Loopback];

        private static ConnectionSettings Settings(ConnectionEncryption? encryption = null, int port = 3307) => new()
        {
            ServerType = ServerType.MySQL,
            ServerName = "db.example.com",
            Port = port,
            UserName = "reader",
            Password = "p;w=d",
            Encryption = encryption
        };

        private static MySqlConnectionStringBuilder Parse(ConnectionSettings settings, string? databaseName = "sakila")
            => new(MySqlClient.ConnectionString(settings, Loopback, databaseName));

        [Fact]
        public void The_connection_string_sets_every_setting_this_app_depends_on()
        {
            var builder = Parse(Settings());

            Assert.Equal("::1,127.0.0.1", builder.Server);
            Assert.Equal(MySqlLoadBalance.FailOver, builder.LoadBalance);
            Assert.Equal(MySqlConnectionProtocol.Sockets, builder.ConnectionProtocol);
            Assert.Equal(3307u, builder.Port);
            Assert.Equal("reader", builder.UserID);
            Assert.Equal("p;w=d", builder.Password);
            Assert.Equal("sakila", builder.Database);
            Assert.Equal(MySqlServerRedirectionMode.Disabled, builder.ServerRedirectionMode);
            Assert.False(builder.AllowLoadLocalInfile);
            Assert.False(builder.AllowPublicKeyRetrieval);
            Assert.True(builder.AllowUserVariables);
            Assert.True(builder.AllowZeroDateTime);
            Assert.False(builder.ConvertZeroDateTime);
            Assert.False(builder.TreatTinyAsBoolean);
            Assert.Equal(MySqlGuidFormat.None, builder.GuidFormat);
            Assert.False(builder.UseAffectedRows);
            Assert.True(builder.Pooling);
            Assert.True(builder.ConnectionReset);
            Assert.Equal("MDBNavigator", builder.ApplicationName);
            Assert.Equal("MySQL/none.invalid", builder.ServerSPN);
        }

        [Fact]
        public void The_host_name_is_never_given_to_the_driver()
        {
            var text = MySqlClient.ConnectionString(Settings(), Loopback, "sakila");

            Assert.DoesNotContain("db.example.com", text);
        }

        [Fact]
        public void The_three_modes_become_preferred_required_and_required_so_the_driver_never_checks_the_certificate_itself()
        {
            Assert.Equal(MySqlSslMode.Preferred, Parse(Settings(ConnectionEncryption.Create(EncryptionMode.Prefer, true, null))).SslMode);
            Assert.Equal(MySqlSslMode.Required, Parse(Settings(ConnectionEncryption.Create(EncryptionMode.Require, true, null))).SslMode);
            Assert.Equal(MySqlSslMode.Required, Parse(Settings(ConnectionEncryption.Create(EncryptionMode.VerifyFull, false, null))).SslMode);
        }

        [Fact]
        public void No_encryption_chosen_is_the_default_preferred()
            => Assert.Equal(MySqlSslMode.Preferred, Parse(Settings()).SslMode);

        [Fact]
        public void Port_0_keeps_the_default_3306()
            => Assert.Equal(3306u, Parse(Settings(port: 0)).Port);

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void No_database_means_none_is_opened(string? databaseName)
            => Assert.Equal("", Parse(Settings(), databaseName).Database);

        [Fact]
        public void The_text_of_a_server_that_needs_tls_for_the_sign_in_method_is_recognised()
        {
            const string text = "Authentication method 'caching_sha2_password' failed. Either use a secure connection, or use RSA public key.";

            Assert.True(MySqlClient.NeedsTls(MySqlErrorCode.UnableToConnectToHost, text));
        }

        [Theory]
        [InlineData(MySqlErrorCode.UnableToConnectToHost, "Unable to connect to any of the specified MySQL hosts.")]
        [InlineData(MySqlErrorCode.AccessDenied, "Access denied for user 'u'@'h' (using password: YES)")]
        public void Other_errors_are_not_taken_for_it(MySqlErrorCode code, string text)
            => Assert.False(MySqlClient.NeedsTls(code, text));

        [Theory]
        [MemberData(nameof(NotSupported))]
        public void A_sign_in_method_the_driver_cant_do_gets_our_message(Exception exception)
            => Assert.Equal(MySqlClient.SignInNotSupported, MySqlClient.SignInProblem(exception));

        public static TheoryData<Exception> NotSupported() =>
        [
            new NotSupportedException("You must install the MySqlConnector.Authentication.Ed25519 package"),
            // A Windows sign-in, which ServerSPN makes fail. The driver wraps its TLS errors in a MySqlException instead.
            new AuthenticationException("The credentials supplied to the package were not recognized")
        ];

        [Theory]
        [MemberData(nameof(Others))]
        public void Anything_else_keeps_its_own_message(Exception exception)
            => Assert.Null(MySqlClient.SignInProblem(exception));

        public static TheoryData<Exception> Others() =>
        [
            // Its message is ours already, and it carries an inner AuthenticationException that must not be taken for one.
            new ServerCertificateException("The server's certificate isn't for \"x\"."),
            new InvalidOperationException("other")
        ];
    }
}
