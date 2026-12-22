using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // A demo with an MS SQL Server sample next to PostgreSQL's (Demo:SqlServerConnection).
    [Collection(SqlServerCollection.Name)]
    public class SqlServerDemoTests
    {
        private readonly DemoSqlServerAppFixture _fixture;

        public SqlServerDemoTests(SqlServerAppFixture fixture) => _fixture = fixture.Demo;

        [Fact]
        public async Task Settings_name_the_sql_server_sample()
        {
            using var client = _fixture.CreateAnonymousClient();

            var settings = await (await client.GetAsync("/api/auth/settings").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            var sample = Assert.Single(settings.GetProperty("demo").GetProperty("otherSamples").EnumerateArray());
            Assert.Equal("MS SQL Server", sample.GetProperty("serverType").GetString());
            Assert.Equal(DemoSqlServerAppFixture.SqlServerConnectionName, sample.GetProperty("name").GetString());
            Assert.DoesNotContain(SqlServerAppFixture.SaPassword, settings.GetRawText());
        }

        [Fact]
        public async Task A_guest_gets_both_samples()
        {
            using var guest = await _fixture.NewGuestAsync();

            var postgres = await ConnectAsync(guest, "/api/demo/connect");
            var sqlServer = await ConnectAsync(guest, "/api/demo/connect?serverType=MS%20SQL%20Server");

            Assert.Equal("PostgreSQL", postgres.GetProperty("serverType").GetString());
            Assert.Equal("MS SQL Server", sqlServer.GetProperty("serverType").GetString());
            Assert.Equal(DemoSqlServerAppFixture.SqlServerConnectionName, sqlServer.GetProperty("connectionName").GetString());
        }

        [Fact]
        public async Task A_forgotten_sql_server_connection_comes_back_under_the_same_id()
        {
            using var guest = await _fixture.NewGuestAsync();
            var connectionId = (await ConnectAsync(guest, "/api/demo/connect?serverType=MS%20SQL%20Server")).GetProperty("connectionId").GetString();
            await guest.Client.PostAsync($"/api/databaseConnection/disconnect/{connectionId}", null).ShouldBeAsync(HttpStatusCode.OK);

            var again = await ConnectAsync(guest, $"/api/demo/reconnect/{connectionId}?serverType=MS%20SQL%20Server");

            Assert.Equal(connectionId, again.GetProperty("connectionId").GetString());
            Assert.Equal("MS SQL Server", again.GetProperty("serverType").GetString());
            await guest.Client.GetAsync($"/api/databaseSchema/databases/{connectionId}").ShouldBeAsync(HttpStatusCode.OK);
        }

        private static async Task<JsonElement> ConnectAsync(ApiSession guest, string url)
            => await (await guest.Client.PostAsync(url, null).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
    }
}
