using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // The server's own files are for its users, not for the demo's guests (docs/specs/sqlite.md, 2.13l).
    [Collection(DemoCollection.Name)]
    public class SqliteDemoTests
    {
        private readonly DemoAppFixture _fixture;

        public SqliteDemoTests(DemoAppFixture fixture) => _fixture = fixture;

        // This app has no folder: the guest is refused before anything asks for one.
        [Theory]
        [InlineData("/api/databaseConnection/connect")]
        [InlineData("/api/databaseConnection/reconnect/x")]
        public async Task A_guest_is_refused(string url)
        {
            using var guest = await _fixture.NewGuestAsync();

            var response = await guest.Client.PostAsJsonAsync(url, SqliteAppFixture.ConnectBody()).ShouldBeAsync(HttpStatusCode.Forbidden);

            Assert.Equal("Not available in the demo.", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task Settings_without_a_folder_do_not_offer_SQLite()
        {
            using var client = _fixture.CreateAnonymousClient();

            var settings = await (await client.GetAsync("/api/auth/settings").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(settings.GetProperty("sqliteEnabled").GetBoolean());
        }
    }
}
