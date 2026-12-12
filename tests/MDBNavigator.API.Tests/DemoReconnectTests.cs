using MDBNavigator.API.Tests.Infrastructure;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // A guest's connection after the server forgot it (an app restart): the guest has no password to type, so the
    // server opens it again from its own settings, under the same id.
    [Collection(DemoCollection.Name)]
    public class DemoReconnectTests
    {
        private readonly DemoAppFixture _fixture;

        public DemoReconnectTests(DemoAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_forgotten_guest_connection_comes_back_under_the_same_id()
        {
            using var guest = await _fixture.NewGuestAsync();
            var connected = await (await guest.Client.PostAsync("/api/demo/connect", null).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var connectionId = connected.GetProperty("connectionId").GetString()!;

            // Forgotten, as after a restart: the server answers NotConnected for it.
            await guest.Client.PostAsync($"/api/databaseConnection/disconnect/{connectionId}", null).ShouldBeAsync(HttpStatusCode.OK);
            var expired = await (await guest.Client.GetAsync($"/api/databaseSchema/databases/{connectionId}")
                .ShouldBeAsync(HttpStatusCode.BadRequest)).JsonAsync();
            Assert.Equal("NotConnected", expired.GetProperty("code").GetString());

            var reconnected = await (await guest.Client.PostAsync($"/api/demo/reconnect/{connectionId}", null)
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(connectionId, reconnected.GetProperty("connectionId").GetString());
            Assert.Equal(DemoAppFixture.ConnectionName, reconnected.GetProperty("connectionName").GetString());
            await guest.Client.GetAsync($"/api/databaseSchema/databases/{connectionId}").ShouldBeAsync(HttpStatusCode.OK);
        }

        [Fact]
        public async Task Only_guests_reconnect_the_demo_connection()
        {
            using var admin = await _fixture.SignInAsAdminAsync();

            await admin.Client.PostAsync($"/api/demo/reconnect/{Guid.NewGuid():N}", null).ShouldBeAsync(HttpStatusCode.Forbidden);
        }
    }
}
