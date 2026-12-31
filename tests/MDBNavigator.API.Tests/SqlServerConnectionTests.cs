using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // Connecting to MS SQL Server; mirrors ConnectionTests.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerConnectionTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerConnectionTests(SqlServerAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task Connect_returns_the_connection()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK);

            var connection = await response.JsonAsync();
            Assert.False(string.IsNullOrEmpty(connection.GetProperty("connectionId").GetString()));
            Assert.Equal("MS SQL Server", connection.GetProperty("serverType").GetString());
            Assert.Equal("smoke", connection.GetProperty("databaseName").GetString());
            Assert.Equal(_fixture.Port, connection.GetProperty("port").GetInt32());
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "EditData", "CopyTable", "ImportCsv", "CopyToOtherTypes", "CopyFromOtherTypes", "DatabaseScripts"], connection.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()));
        }

        [Fact]
        public async Task A_wrong_password_fails_the_connect()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody(password: "wrong-password-1"))
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            var message = await response.ErrorMessageAsync();
            Assert.Equal("Connection failed: Login failed for user 'sa'.", message);
            Assert.DoesNotContain("wrong-password-1", message);
        }

        [Fact]
        public async Task A_database_the_login_cannot_open_fails_the_connect()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect",
                    _fixture.ConnectBody(SqlServerAppFixture.LimitedUser, SqlServerAppFixture.LimitedPassword, SqlServerAppFixture.ClosedDatabase))
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            var message = await response.ErrorMessageAsync();
            Assert.StartsWith("Connection failed: ", message);
            Assert.Contains("Cannot open database \"schema_closed\" requested by the login.", message);
        }

        [Fact]
        public async Task A_connect_without_a_database_works()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var body = _fixture.ConnectBody(SqlServerAppFixture.LimitedUser, SqlServerAppFixture.LimitedPassword, databaseName: null);
            var connectionId = await _fixture.ConnectAsync(session, body);

            // The login's default database is smoke.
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
}
