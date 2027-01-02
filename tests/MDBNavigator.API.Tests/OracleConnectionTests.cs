using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests
{
    // Connecting to Oracle. Written once, run against Oracle Free and XE.
    public abstract class OracleConnectionTests
    {
        private readonly OracleServerFixture _fixture;

        protected OracleConnectionTests(OracleServerFixture fixture) => _fixture = fixture;

        // The message of a connect that fails. No answer shows a password or the driver's web address.
        private async Task<string> RefusedMessageAsync(object body)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", body).ShouldBeAsync(HttpStatusCode.BadRequest);
            var message = await response.ErrorMessageAsync();
            Assert.DoesNotContain(OracleServerFixture.Password, message);
            Assert.DoesNotContain(OracleServerFixture.UserPassword, message);
            Assert.DoesNotContain("docs.oracle.com", message);
            return message;
        }

        [Fact]
        public async Task Connect_returns_the_connection_with_the_schema_that_was_opened()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var connection = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(string.IsNullOrEmpty(connection.GetProperty("connectionId").GetString()));
            Assert.Equal("Oracle", connection.GetProperty("serverType").GetString());
            // The service stays what was typed: a reconnect sends it again.
            Assert.Equal(_fixture.Service, connection.GetProperty("databaseName").GetString());
            Assert.Equal("SMOKE", connection.GetProperty("openDatabaseName").GetString());
            Assert.Equal(_fixture.Port, connection.GetProperty("port").GetInt32());
            Assert.Equal("prefer", connection.GetProperty("encryption").GetString());
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "CancelQuery", "EditData", "CopyTable", "ImportCsv", "CopyToOtherTypes", "CopyFromOtherTypes"], connection.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        }

        // The server takes Oracle's own encryption without any setting.
        [Fact]
        public async Task A_connect_that_requires_encryption_works()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            await _fixture.ConnectAsync(session, _fixture.ConnectBody(encryption: "require"));
        }

        [Theory]
        [InlineData("wrong-password-1", "Connection failed: The user name or the password is wrong.")]
        public async Task A_wrong_password_fails_the_connect_without_showing_it(string password, string expected)
        {
            var message = await RefusedMessageAsync(_fixture.ConnectBody(password: password));

            Assert.Equal(expected, message);
            Assert.DoesNotContain(password, message);
        }

        // The password that the pool's connections were opened with doesn't count for another one.
        [Fact]
        public async Task A_wrong_password_is_refused_although_the_pool_has_a_connection()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            await _fixture.ConnectAsync(session);

            Assert.Equal("Connection failed: The user name or the password is wrong.", await RefusedMessageAsync(_fixture.ConnectBody(password: "wrong-password-1")));
        }

        [Fact]
        public async Task An_unknown_service_is_named()
            => Assert.Equal("Connection failed: The server has no service \"NOSUCH\". Its administrator can list the names with \"lsnrctl services\".",
                await RefusedMessageAsync(_fixture.ConnectBody(serviceName: "NOSUCH")));

        [Theory]
        [InlineData(OracleServerFixture.LockedUser, "The account is locked. An administrator can unlock it.")]
        [InlineData(OracleServerFixture.ExpiredUser, "The password has expired. Change it with one of Oracle's own tools, or ask an administrator, then connect again.")]
        [InlineData(OracleServerFixture.NothingUser, "This account may not sign in: it doesn't have the CREATE SESSION privilege.")]
        public async Task An_account_that_may_not_sign_in_gets_its_reason(string user, string expected)
            => Assert.Equal("Connection failed: " + expected, await RefusedMessageAsync(_fixture.ConnectBody(user, OracleServerFixture.UserPassword)));

        [Fact]
        public async Task SYS_is_told_that_it_cannot_sign_in_this_way()
            => Assert.Equal("Connection failed: SYS can sign in only as SYSDBA, which this app doesn't support. Use another account.",
                await RefusedMessageAsync(_fixture.ConnectBody("sys")));

        [Theory]
        [InlineData(OracleServerFixture.QuotedPasswordUser, OracleServerFixture.QuotedPassword, "SCHEMA_QUOTED")]
        [InlineData("\"Mixed Case\"", OracleServerFixture.UserPassword, OracleServerFixture.MixedCaseUser)]
        public async Task Quotes_and_semicolons_in_a_sign_in_reach_the_server_as_they_are(string user, string password, string schema)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var connection = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody(user, password))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(schema, connection.GetProperty("openDatabaseName").GetString());
        }

        [Fact]
        public async Task A_double_quote_in_a_password_is_refused()
            => Assert.StartsWith("Connection failed: Oracle allows no double quote", await RefusedMessageAsync(_fixture.ConnectBody(password: "a'b\"c")));

        // "/" would sign in with the account the app runs as.
        [Fact]
        public async Task A_slash_as_the_user_is_refused()
            => Assert.Equal("Connection failed: Sign in with a user name and a password.", await RefusedMessageAsync(_fixture.ConnectBody("/")));

        [Fact]
        public async Task A_closed_port_says_that_nothing_listens()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            var message = await RefusedMessageAsync(new
            {
                serverType = "Oracle",
                serverName = "127.0.0.1",
                port,
                userName = OracleServerFixture.User,
                password = OracleServerFixture.Password,
                databaseName = _fixture.Service
            });

            Assert.Equal($"Connection failed: Nothing listens on 127.0.0.1:{port}. Check the host and the port.", message);
        }

        // The server's own port speaks no TLS, so a checked certificate can't be had there.
        [Fact]
        public async Task A_checked_certificate_needs_a_port_with_TLS()
        {
            var message = await RefusedMessageAsync(_fixture.ConnectBody(encryption: "verify-full"));

            Assert.Contains("doesn't answer with TLS", message);
        }

        [Theory]
        [InlineData("", "Service name is required.")]
        [InlineData("x)(ADDRESS=", "The service name may contain only letters, digits, '.', '_', '-', '$' and '#'.")]
        public async Task A_bad_service_name_is_refused(string serviceName, string expected)
            => Assert.Contains(expected, await RefusedMessageAsync(_fixture.ConnectBody(serviceName: serviceName)));

        [Fact]
        public async Task A_mode_that_Oracle_does_not_have_is_refused()
            => Assert.Contains("Encryption must be prefer, require or verify-full.", await RefusedMessageAsync(_fixture.ConnectBody(encryption: "mandatory")));

        [Fact]
        public async Task Reconnect_keeps_the_connection_id_and_has_no_validator_to_rely_on()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var route = $"/api/databaseConnection/reconnect/{connectionId}";

            var reconnected = await (await session.Client.PostAsJsonAsync(route, _fixture.ConnectBody()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal(connectionId, reconnected.GetProperty("connectionId").GetString());
            Assert.Equal("SMOKE", reconnected.GetProperty("openDatabaseName").GetString());

            var refused = await session.Client.PostAsJsonAsync(route, _fixture.ConnectBody(serviceName: "")).ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal("Reconnection failed: Service name is required.", await refused.ErrorMessageAsync());
        }

        [Fact]
        public async Task Disconnect_forgets_the_connection()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            await session.Client.PostAsync($"/api/databaseConnection/disconnect/{connectionId}", content: null).ShouldBeAsync(HttpStatusCode.OK);

            var response = await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database=SMOKE")
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("Not Connected", await response.ErrorMessageAsync());
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleConnectionTestsOnFree : OracleConnectionTests
    {
        public OracleConnectionTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleConnectionTestsOnXe : OracleConnectionTests
    {
        public OracleConnectionTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
