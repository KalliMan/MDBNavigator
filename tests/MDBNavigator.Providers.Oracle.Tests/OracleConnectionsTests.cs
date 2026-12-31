using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using System.Net;

namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleConnectionsTests
    {
        private static ConnectionSettings Settings(string userName = "scott", string password = "p;a ss'w=rd") => new()
        {
            ServerType = ServerType.Oracle,
            ServerName = "db.example.test",
            Port = 1521,
            UserName = userName,
            Password = password,
            DatabaseName = "FREEPDB1"
        };

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void The_connection_string_opens_nothing_that_nobody_asked_for(bool pooled)
        {
            var connections = new OracleConnections(Settings(), [IPAddress.Parse("192.0.2.7")]);

            var read = new OracleConnectionStringBuilder(connections.ConnectionString(pooled, address: null, useTls: false));

            Assert.Equal(pooled, read.Pooling);
            Assert.Equal("false", read.Enlist, ignoreCase: true);
            Assert.False(read.HAEvents);
            Assert.False(read.LoadBalancing);
            Assert.False(read.SelfTuning);
            Assert.False(read.PersistSecurityInfo);
            Assert.Equal(0, read.MinPoolSize);
            Assert.Equal("p;a ss'w=rd", read.Password);
            // The checked address and never the host's name.
            Assert.Contains("(HOST=192.0.2.7)", read.DataSource);
            Assert.DoesNotContain("db.example.test", read.DataSource);
        }

        [Fact]
        public void With_a_checked_certificate_it_names_the_one_address_that_was_checked()
        {
            var connections = new OracleConnections(Settings(), [IPAddress.Parse("192.0.2.7"), IPAddress.Parse("192.0.2.8")]);

            var read = new OracleConnectionStringBuilder(connections.ConnectionString(pooled: true, IPAddress.Parse("192.0.2.8"), useTls: true));

            Assert.Contains("(PROTOCOL=TCPS)(HOST=192.0.2.8)", read.DataSource);
            Assert.DoesNotContain("192.0.2.7", read.DataSource);
        }

        // Read by the driver's connection itself, not only by the builder that wrote it: the two don't agree about every value.
        [Theory]
        [InlineData("p;a ss'w=rd")]
        [InlineData("';;User Id=/;")]
        [InlineData("x;;DBA Privilege=SYSDBA;")]
        [InlineData("a;Data Source=elsewhere")]
        [InlineData("'")]
        [InlineData("{x}")]
        [InlineData("  spaced  ")]
        public void Typed_text_stays_a_value_in_the_connection_string(string typed)
        {
            foreach (var settings in new[] { Settings(password: typed), Settings(userName: typed) })
            {
                var connections = new OracleConnections(settings, [IPAddress.Parse("192.0.2.7")]);
                var written = connections.ConnectionString(pooled: true, address: null, useTls: false);

                using var connection = new OracleConnection(written);

                Assert.Equal(new OracleConnectionStringBuilder(written).DataSource, connection.DataSource);
            }
        }

        [Theory]
        [InlineData("scott", "a'b\"c")]
        [InlineData("scott", "wrong\"")]
        [InlineData("scott", "'\";;User Id=/;")]
        [InlineData("a\"b", "x")]
        [InlineData("\"a\"b\"", "x")]
        [InlineData("\"\"", "x")]
        [InlineData("\"a'b\"", "x")]
        public async Task A_double_quote_that_Oracle_cannot_have_is_refused_before_anything_is_sent(string userName, string password)
        {
            var connections = new OracleConnections(Settings(userName, password), [IPAddress.Loopback]);

            var exception = await Assert.ThrowsAsync<ArgumentException>(() => connections.OpenAsync(schema: null, pooled: false, CancellationToken.None));

            Assert.StartsWith("Oracle allows no double quote", exception.Message);
        }

        [Fact]
        public void The_apps_own_statements_have_a_time_limit()
            => Assert.Equal(30, OracleCommands.Command("select 1 from dual").CommandTimeout);

        // "/" asks for a sign-in with the account the app runs as.
        [Theory]
        [InlineData("/")]
        [InlineData(" /@other")]
        [InlineData("")]
        [InlineData("  ")]
        public async Task A_sign_in_without_a_user_name_is_refused_before_anything_is_sent(string userName)
        {
            var connections = new OracleConnections(Settings(userName), [IPAddress.Loopback]);

            var exception = await Assert.ThrowsAsync<ArgumentException>(() => connections.OpenAsync(schema: null, pooled: false, CancellationToken.None));

            Assert.Equal("Sign in with a user name and a password.", exception.Message);
        }
    }
}
