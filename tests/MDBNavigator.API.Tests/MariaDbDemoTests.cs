using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // A demo with a MariaDB sample next to PostgreSQL's (Demo:MySqlConnection).
    [Collection(MariaDbCollection.Name)]
    public class MariaDbDemoTests
    {
        private readonly DemoMariaDbAppFixture _fixture;

        public MariaDbDemoTests(MariaDbAppFixture fixture) => _fixture = fixture.Demo;

        [Fact]
        public async Task Settings_name_the_mariadb_sample()
        {
            using var client = _fixture.CreateAnonymousClient();

            var settings = await (await client.GetAsync("/api/auth/settings").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            var sample = Assert.Single(settings.GetProperty("demo").GetProperty("otherSamples").EnumerateArray());
            // One entry for MySQL and MariaDB, under MySQL's name.
            Assert.Equal("MySQL", sample.GetProperty("serverType").GetString());
            Assert.Equal(DemoMariaDbAppFixture.MariaDbConnectionName, sample.GetProperty("name").GetString());
            Assert.DoesNotContain(MySqlServerFixture.RootPassword, settings.GetRawText());
        }

        [Fact]
        public async Task A_guest_gets_both_samples()
        {
            using var guest = await _fixture.NewGuestAsync();

            var postgres = await ConnectAsync(guest, "/api/demo/connect");
            var mariaDb = await ConnectAsync(guest, "/api/demo/connect?serverType=MySQL");

            Assert.Equal("PostgreSQL", postgres.GetProperty("serverType").GetString());
            Assert.Equal("MySQL", mariaDb.GetProperty("serverType").GetString());
            Assert.Equal(DemoMariaDbAppFixture.MariaDbConnectionName, mariaDb.GetProperty("connectionName").GetString());
        }

        [Fact]
        public async Task A_forgotten_mariadb_connection_comes_back_under_the_same_id()
        {
            using var guest = await _fixture.NewGuestAsync();
            var connectionId = (await ConnectAsync(guest, "/api/demo/connect?serverType=MySQL")).GetProperty("connectionId").GetString();
            await guest.Client.PostAsync($"/api/databaseConnection/disconnect/{connectionId}", null).ShouldBeAsync(HttpStatusCode.OK);

            var again = await ConnectAsync(guest, $"/api/demo/reconnect/{connectionId}?serverType=MySQL");

            Assert.Equal(connectionId, again.GetProperty("connectionId").GetString());
            Assert.Equal("MySQL", again.GetProperty("serverType").GetString());
            await guest.Client.GetAsync($"/api/databaseSchema/databases/{connectionId}").ShouldBeAsync(HttpStatusCode.OK);
        }

        private static async Task<JsonElement> ConnectAsync(ApiSession guest, string url)
            => await (await guest.Client.PostAsync(url, null).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
    }
}
