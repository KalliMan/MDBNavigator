using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // MongoDB in the guard's Public mode: refused before anything is sent, on every way in. Mirrors SqlServerGuardTests, whose last fact
    // proves that the fixture's app runs in Public mode.
    [Collection(PublicGuardCollection.Name)]
    public class MongoPublicGuardTests
    {
        private readonly PublicGuardAppFixture _fixture;

        public MongoPublicGuardTests(PublicGuardAppFixture fixture) => _fixture = fixture;

        // Nothing listens there, and nothing needs to: the guard refuses first.
        private static object MongoBody(string password = "Not-used-1", Guid? savedConnectionId = null) => new
        {
            serverType = "MongoDB",
            serverName = "127.0.0.1",
            port = 27017,
            userName = "ann",
            password,
            savedConnectionId
        };

        [Fact]
        public async Task A_MongoDB_connect_is_refused()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", MongoBody()).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Connection failed: " + MongoGuardTests.Refused, await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_MongoDB_reconnect_is_refused()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{Guid.NewGuid()}", MongoBody()).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Reconnection failed: " + MongoGuardTests.Refused, await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_saved_MongoDB_connection_with_a_remembered_password_is_refused()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var created = await session.Client.PostAsJsonAsync("/api/savedConnections", new
            {
                name = "Remembered MongoDB",
                serverType = "MongoDB",
                serverName = "127.0.0.1",
                port = 27017,
                userName = "ann",
                rememberPassword = true,
                password = "Not-used-1"
            }).ShouldBeAsync(HttpStatusCode.Created);
            var savedConnectionId = (await created.JsonAsync()).GetProperty("id").GetGuid();

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", MongoBody(password: "", savedConnectionId)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Connection failed: " + MongoGuardTests.Refused, await response.ErrorMessageAsync());
        }
    }
}
