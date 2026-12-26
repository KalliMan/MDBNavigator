using MDBNavigator.Providers.Abstractions;
using System.Net;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // What the driver is told. How it then behaves is in the API tests (MongoConnectionTests, MongoDirectConnectionTests).
    public class MongoClustersTests
    {
        private static ConnectionSettings Settings(string userName = "ann", string? database = null, EncryptionMode mode = EncryptionMode.Prefer) => new()
        {
            ServerType = ServerType.MongoDB, ServerName = "db.example.test", Port = 27017, UserName = userName, Password = userName.Length == 0 ? "" : "secret",
            DatabaseName = database, Encryption = ConnectionEncryption.Create(mode, true, null)
        };

        private static MongoDB.Driver.MongoClientSettings For(ConnectionSettings settings, bool tls = false)
            => MongoClusters.SettingsFor(settings, IPAddress.Parse("192.0.2.7"), tls, new TaskCompletionSource<Exception>());

        [Fact]
        public void The_driver_gets_the_checked_address_and_no_other()
        {
            var settings = For(Settings());

            Assert.Equal(new MongoDB.Driver.MongoServerAddress("192.0.2.7", 27017), Assert.Single(settings.Servers));
            Assert.True(settings.DirectConnection);
            Assert.Equal("MDBNavigator", settings.ApplicationName);
            Assert.Equal(MongoDB.Driver.Core.Servers.ServerMonitoringMode.Poll, settings.ServerMonitoringMode);
            Assert.False(settings.RetryReads);
            Assert.False(settings.RetryWrites);
        }

        [Theory]
        [InlineData(null, "admin")]
        [InlineData("", "admin")]
        [InlineData("app", "app")]
        public void The_user_is_looked_up_in_the_Database_field(string? database, string expected)
        {
            var credential = For(Settings(database: database)).Credential;

            Assert.Equal(expected, credential.Source);
            Assert.Equal("ann", credential.Username);
            // SCRAM-SHA-1 or -256, as the server has it: never a mechanism that sends the password.
            Assert.Null(credential.Mechanism);
        }

        [Fact]
        public void Without_a_user_nobody_signs_in() => Assert.Null(For(Settings(userName: "")).Credential);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TLS_is_as_it_was_found(bool tls) => Assert.Equal(tls, For(Settings(), tls).UseTls);

        [Fact]
        public void Two_clients_never_share_what_the_driver_keeps()
            => Assert.NotEqual(For(Settings()).ClusterConfigurator, For(Settings()).ClusterConfigurator);

        [Fact]
        public void A_failed_sign_in_says_where_the_user_was_looked_up()
        {
            Assert.Equal("Sign-in failed: wrong user name or password. The user was looked up in the database \"admin\"; for a user of another database, "
                + "put its name into the Database field.", MongoClusters.SignInFailed(Settings()));
            Assert.Equal("Sign-in failed: wrong user name or password. The user was looked up in the database \"app\", from the Database field; for a user of "
                + "\"admin\", leave the field empty.", MongoClusters.SignInFailed(Settings(database: "app")));
        }
    }
}
