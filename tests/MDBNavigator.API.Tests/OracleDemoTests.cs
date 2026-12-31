using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // The demo has no Oracle and no guest connects to one (docs/specs/oracle.md, decision 2). Needs no Oracle server.
    [Collection(DemoCollection.Name)]
    public class OracleDemoTests
    {
        private readonly DemoAppFixture _fixture;

        public OracleDemoTests(DemoAppFixture fixture) => _fixture = fixture;

        [Theory]
        [InlineData("/api/databaseConnection/connect")]
        [InlineData("/api/databaseConnection/reconnect/x")]
        public async Task A_guest_is_refused(string url)
        {
            using var guest = await _fixture.NewGuestAsync();

            var response = await guest.Client.PostAsJsonAsync(url, new
            {
                serverType = "Oracle",
                serverName = "db.example.test",
                port = 1521,
                userName = "scott",
                password = "Not-used-1",
                databaseName = "FREEPDB1"
            }).ShouldBeAsync(HttpStatusCode.Forbidden);

            Assert.Equal("Not available in the demo.", await response.ErrorMessageAsync());
        }

        // What the build has; the UI hides it from guests.
        [Fact]
        public async Task The_settings_say_that_this_build_has_Oracle()
        {
            using var client = _fixture.CreateAnonymousClient();

            var settings = await (await client.GetAsync("/api/auth/settings").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(settings.GetProperty("oracleEnabled").GetBoolean());
        }
    }
}
