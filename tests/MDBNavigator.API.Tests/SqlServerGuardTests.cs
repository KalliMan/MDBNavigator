using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // MS SQL Server in the guard's Public mode (spec decision 8a): refused before anything is sent, on connect and reconnect.
    [Collection(PublicGuardCollection.Name)]
    public class SqlServerGuardTests
    {
        private const string SqlServerRefused = "MS SQL Server connections aren't allowed on this server: "
            + "SQL Server can send a connection on to another address, which this server's address check can't follow.";

        private readonly PublicGuardAppFixture _fixture;

        public SqlServerGuardTests(PublicGuardAppFixture fixture) => _fixture = fixture;

        // Nothing listens there, and nothing needs to: the guard refuses first.
        private static object SqlServerBody() => new
        {
            serverType = "MS SQL Server",
            serverName = "127.0.0.1",
            port = 1433,
            userName = "sa",
            password = "Not-used-1",
            databaseName = "master"
        };

        [Fact]
        public async Task A_SQL_Server_connect_is_refused()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", SqlServerBody())
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Connection failed: " + SqlServerRefused, await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_SQL_Server_reconnect_is_refused()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{Guid.NewGuid()}", SqlServerBody())
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Reconnection failed: " + SqlServerRefused, await response.ErrorMessageAsync());
        }

        // The third way in: a saved connection with a remembered password, connected by id with an empty password field.
        // The guard sits in DatabaseConnector, behind every path, so this is refused like a typed connect.
        [Fact]
        public async Task A_saved_SQL_Server_connection_with_a_remembered_password_is_refused()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var created = await session.Client.PostAsJsonAsync("/api/savedConnections", new
            {
                name = "Remembered SQL Server",
                serverType = "MS SQL Server",
                serverName = "127.0.0.1",
                port = 1433,
                databaseName = "master",
                userName = "sa",
                color = (string?)null,
                rememberPassword = true,
                password = "Not-used-1"
            }).ShouldBeAsync(HttpStatusCode.Created);
            var savedConnectionId = (await created.JsonAsync()).GetProperty("id").GetGuid();

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", new
            {
                serverType = "MS SQL Server",
                serverName = "127.0.0.1",
                port = 1433,
                userName = "sa",
                password = "",
                databaseName = "master",
                savedConnectionId
            }).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Connection failed: " + SqlServerRefused, await response.ErrorMessageAsync());
        }

        // Proves the fixture's app really runs in Public mode, so the two facts above test what they claim.
        [Fact]
        public async Task PostgreSQL_here_is_refused_as_a_local_address()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal(
                $"Connection failed: Connections to private or local network addresses aren't allowed on this server ({_fixture.PgHost}).",
                await response.ErrorMessageAsync());
        }
    }
}
