using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // Oracle in the guard's Public mode (docs/specs/oracle.md, decision 9): refused before anything is sent, on connect and reconnect.
    // Needs no Oracle server.
    [Collection(PublicGuardCollection.Name)]
    public class OracleGuardTests
    {
        private const string OracleRefused = "Oracle connections aren't allowed on this server: "
            + "an Oracle server can send a connection on to another address, which this server's address check can't follow.";

        private readonly PublicGuardAppFixture _fixture;

        public OracleGuardTests(PublicGuardAppFixture fixture) => _fixture = fixture;

        private static object OracleBody() => new
        {
            serverType = "Oracle",
            serverName = "127.0.0.1",
            port = 1521,
            userName = "system",
            password = "Not-used-1",
            databaseName = "FREEPDB1"
        };

        [Theory]
        [InlineData("connect", "Connection failed: ")]
        [InlineData("reconnect/x", "Reconnection failed: ")]
        public async Task An_Oracle_connect_is_refused(string route, string prefix)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/" + route, OracleBody()).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal(prefix + OracleRefused, await response.ErrorMessageAsync());
        }

        // The third way in: a saved connection with a remembered password, connected by id with an empty password field.
        [Fact]
        public async Task A_saved_Oracle_connection_with_a_remembered_password_is_refused()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var created = await session.Client.PostAsJsonAsync("/api/savedConnections", new
            {
                name = "Remembered Oracle",
                serverType = "Oracle",
                serverName = "127.0.0.1",
                port = 1521,
                databaseName = "FREEPDB1",
                userName = "system",
                color = (string?)null,
                rememberPassword = true,
                password = "Not-used-1"
            }).ShouldBeAsync(HttpStatusCode.Created);
            var savedConnectionId = (await created.JsonAsync()).GetProperty("id").GetGuid();

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", new
            {
                serverType = "Oracle",
                serverName = "127.0.0.1",
                port = 1521,
                userName = "system",
                password = "",
                databaseName = "FREEPDB1",
                savedConnectionId
            }).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Connection failed: " + OracleRefused, await response.ErrorMessageAsync());
        }
    }
}
