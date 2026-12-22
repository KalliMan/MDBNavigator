using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // The encryption choices on MySQL and MariaDB; mirrors SqlServerEncryptionTests. Both servers make their own certificate
    // at the first start, which no authority signed. The check with a certificate that is right is in tools/tls-check.
    public abstract class MySqlEncryptionTests
    {
        private readonly MySqlServerFixture _fixture;

        protected MySqlEncryptionTests(MySqlServerFixture fixture) => _fixture = fixture;

        private object SavedBody(string name, string? encryption = null) => new
        {
            name,
            serverType = "MySQL",
            serverName = _fixture.Host,
            port = _fixture.Port,
            databaseName = MySqlServerFixture.Database,
            userName = MySqlServerFixture.RootUser,
            rememberPassword = false,
            encryption
        };

        [Fact]
        public async Task The_default_is_prefer_without_checking_and_the_result_says_so()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK);

            var connection = await response.JsonAsync();
            Assert.Equal("prefer", connection.GetProperty("encryption").GetString());
            Assert.True(connection.GetProperty("trustServerCertificate").GetBoolean());
        }

        [Fact]
        public async Task Require_connects()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            await _fixture.ConnectAsync(session, _fixture.ConnectBody(encryption: "require"));
        }

        // On MariaDB this guards against the driver's own VerifyFull: it connects to this server in spite of the certificate no
        // authority signed (11.4 and later accept a server that proves it knows the password's hash), so only the app's own check
        // stops it.
        [Fact]
        public async Task Verify_full_refuses_a_certificate_no_authority_signed_on_connect_and_on_reconnect()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var connect = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody(encryption: "verify-full"))
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            var reconnect = await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", _fixture.ConnectBody(encryption: "verify-full"))
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            var connectMessage = await connect.ErrorMessageAsync();
            var reconnectMessage = await reconnect.ErrorMessageAsync();
            foreach (var message in new[] { connectMessage, reconnectMessage })
            {
                Assert.Contains("isn't from an authority this server trusts", message);
                Assert.EndsWith("set SSL mode to \"REQUIRED\".", message);
            }
            Assert.StartsWith("Reconnection failed: ", reconnectMessage);
        }

        [Theory]
        [InlineData("mandatory")]
        [InlineData("strict")]
        public async Task SQL_Servers_modes_are_refused_on_connect_and_on_save(string mode)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var connect = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody(encryption: mode))
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            var save = await session.Client.PostAsJsonAsync("/api/savedConnections", SavedBody("Wrong", mode))
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            // The validator puts its own text around the message.
            Assert.Contains("Encryption must be prefer, require or verify-full.", await connect.ErrorMessageAsync());
            Assert.Contains("Encryption must be prefer, require or verify-full.", await save.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_saved_connection_keeps_and_returns_verify_full()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var created = await session.Client.PostAsJsonAsync("/api/savedConnections", SavedBody("Checked", "verify-full"))
                .ShouldBeAsync(HttpStatusCode.Created);
            Assert.Equal("verify-full", (await created.JsonAsync()).GetProperty("encryption").GetString());

            var list = await session.Client.GetAsync("/api/savedConnections").ShouldBeAsync(HttpStatusCode.OK);
            Assert.Contains("\"verify-full\"", await list.Content.ReadAsStringAsync());
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlEncryptionTestsOnMySql : MySqlEncryptionTests
    {
        public MySqlEncryptionTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlEncryptionTestsOnMariaDb : MySqlEncryptionTests
    {
        public MySqlEncryptionTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
