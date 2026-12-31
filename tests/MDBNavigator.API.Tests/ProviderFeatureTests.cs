using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // The features the connect results of PostgreSQL list, in the enum's order (DatabaseFeature).
    internal static class ProviderFeatureNames
    {
        public static readonly string[] All =
            ["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "CancelQuery", "EditData", "CopyTable", "ImportCsv", "CopyToOtherTypes", "CopyFromOtherTypes", "DatabaseScripts"];
    }

    [Collection(ApiCollection.Name)]
    public class ProviderFeatureTests
    {
        private readonly AppFixture _fixture;

        public ProviderFeatureTests(AppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_PostgreSQL_connection_has_every_feature()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var connected = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(ProviderFeatureNames.All, connected.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        }

        [Fact]
        public async Task A_reconnect_lists_them_too()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();

            var reconnected = await (await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(ProviderFeatureNames.All, reconnected.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        }
    }

    [Collection(DemoCollection.Name)]
    public class ProviderFeatureGuestTests
    {
        private readonly DemoAppFixture _fixture;

        public ProviderFeatureGuestTests(DemoAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task The_demo_connection_lists_every_feature()
        {
            using var guest = await _fixture.NewGuestAsync();

            var connected = await (await guest.Client.PostAsync("/api/demo/connect", null).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(ProviderFeatureNames.All, connected.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        }

        [Fact]
        public async Task The_demo_reconnect_lists_every_feature()
        {
            using var guest = await _fixture.NewGuestAsync();
            var connected = await (await guest.Client.PostAsync("/api/demo/connect", null).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var connectionId = connected.GetProperty("connectionId").GetString()!;
            await guest.Client.PostAsync($"/api/databaseConnection/disconnect/{connectionId}", null).ShouldBeAsync(HttpStatusCode.OK);

            var reconnected = await (await guest.Client.PostAsync($"/api/demo/reconnect/{connectionId}", null)
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(connectionId, reconnected.GetProperty("connectionId").GetString());
            Assert.Equal(ProviderFeatureNames.All, reconnected.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        }
    }
}
