using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // Connecting to MySQL and MariaDB; mirrors SqlServerConnectionTests. Written once, run against both servers.
    public abstract class MySqlConnectionTests
    {
        private readonly MySqlServerFixture _fixture;

        protected MySqlConnectionTests(MySqlServerFixture fixture) => _fixture = fixture;

        // The message of a connect that fails.
        private protected async Task<string> RefusedMessageAsync(object body)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", body).ShouldBeAsync(HttpStatusCode.BadRequest);
            return await response.ErrorMessageAsync();
        }

        [Fact]
        public async Task Connect_returns_the_connection_with_its_features()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK);

            var connection = await response.JsonAsync();
            Assert.False(string.IsNullOrEmpty(connection.GetProperty("connectionId").GetString()));
            Assert.Equal("MySQL", connection.GetProperty("serverType").GetString());
            Assert.Equal("smoke", connection.GetProperty("databaseName").GetString());
            Assert.Equal(_fixture.Port, connection.GetProperty("port").GetInt32());
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "CancelQuery", "EditData", "CopyTable", "ImportCsv", "CopyToOtherTypes", "CopyFromOtherTypes", "DatabaseScripts"], connection.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        }

        [Fact]
        public async Task A_wrong_password_fails_the_connect_without_showing_it()
        {
            var message = await RefusedMessageAsync(_fixture.ConnectBody(password: "wrong-password-1"));

            Assert.StartsWith("Connection failed: Access denied for user 'root'@", message);
            Assert.DoesNotContain("wrong-password-1", message);
        }

        [Fact]
        public async Task An_unknown_database_fails_the_connect()
            => Assert.Equal("Connection failed: Unknown database 'nosuch'", await RefusedMessageAsync(_fixture.ConnectBody(databaseName: "nosuch")));

        [Fact]
        public async Task A_database_the_user_has_no_right_on_fails_the_connect()
        {
            var body = _fixture.ConnectBody(MySqlServerFixture.NothingUser, MySqlServerFixture.NothingPassword);

            Assert.Equal("Connection failed: Access denied for user 'schema_nothing'@'%' to database 'smoke'", await RefusedMessageAsync(body));
        }

        [Fact]
        public async Task A_connect_without_a_database_works()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(databaseName: null));

            var response = await session.Client.GetAsync($"/api/databaseSchema/databases/{connectionId}").ShouldBeAsync(HttpStatusCode.OK);
            Assert.Contains("smoke", (await response.JsonAsync()).GetProperty("databases").Strings("name"));
        }

        [Fact]
        public async Task Reconnect_keeps_the_connection_id()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK);

            Assert.Equal(connectionId, (await response.JsonAsync()).GetProperty("connectionId").GetString());
        }

        [Fact]
        public async Task Disconnect_forgets_the_connection()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            await session.Client.PostAsync($"/api/databaseConnection/disconnect/{connectionId}", content: null).ShouldBeAsync(HttpStatusCode.OK);

            var response = await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database=smoke")
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("Not Connected", await response.ErrorMessageAsync());
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlConnectionTestsOnMySql : MySqlConnectionTests
    {
        public MySqlConnectionTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlConnectionTestsOnMariaDb : MySqlConnectionTests
    {
        private readonly MariaDbAppFixture _fixture;

        public MySqlConnectionTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture) => _fixture = fixture;

        // MariaDB only: ed25519 is a sign-in method of MariaDB that MySQL doesn't have. The driver can't do it without a package
        // this app doesn't use, and says so in words about its own settings, so the app gives its own message.
        [Fact]
        public async Task An_account_with_ed25519_gets_the_apps_own_message()
        {
            var body = _fixture.ConnectBody(MariaDbAppFixture.Ed25519User, MariaDbAppFixture.Ed25519Password);

            Assert.Equal("Connection failed: This account's sign-in method isn't supported. "
                + "Use an account that signs in with caching_sha2_password or mysql_native_password.", await RefusedMessageAsync(body));
        }
    }
}
