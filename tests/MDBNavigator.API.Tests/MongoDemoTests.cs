using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // A demo with a FerretDB sample next to PostgreSQL's (Demo:MongoDbConnection). On FerretDB alone: that is what the demo runs.
    // What a guest can't do there: MongoGuestWriteTests.
    [Collection(FerretDbCollection.Name)]
    public class MongoDemoTests
    {
        private readonly DemoMongoAppFixture _fixture;

        public MongoDemoTests(FerretDbAppFixture fixture) => _fixture = fixture.Demo;

        [Fact]
        public async Task Settings_name_the_mongodb_sample()
        {
            using var client = _fixture.CreateAnonymousClient();

            var settings = await (await client.GetAsync("/api/auth/settings").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            var sample = Assert.Single(settings.GetProperty("demo").GetProperty("otherSamples").EnumerateArray());
            Assert.Equal("MongoDB", sample.GetProperty("serverType").GetString());
            Assert.Equal(DemoMongoAppFixture.MongoDbConnectionName, sample.GetProperty("name").GetString());
            Assert.DoesNotContain(MongoServerFixture.RootPassword, settings.GetRawText());
        }

        [Fact]
        public async Task A_guest_gets_both_samples()
        {
            using var guest = await _fixture.NewGuestAsync();

            var postgres = await ConnectAsync(guest, "/api/demo/connect");
            var mongoDb = await ConnectAsync(guest, "/api/demo/connect?serverType=MongoDB");

            Assert.Equal("PostgreSQL", postgres.GetProperty("serverType").GetString());
            Assert.Equal("MongoDB", mongoDb.GetProperty("serverType").GetString());
            Assert.Equal(DemoMongoAppFixture.MongoDbConnectionName, mongoDb.GetProperty("connectionName").GetString());
        }

        // The connection the demo itself makes may only read, as one a guest makes.
        [Fact]
        public async Task A_guest_reads_the_sample_and_cannot_write_to_it()
        {
            using var guest = await _fixture.NewGuestAsync();
            var connectionId = (await ConnectAsync(guest, "/api/demo/connect?serverType=MongoDB")).GetProperty("connectionId").GetString()!;
            await using var hub = await guest.ListenAsync();

            Assert.Equal("Completed", (await RunAsync(guest, connectionId, "db.films.find()", hub)).GetProperty("status").GetString());
            var refused = await RunAsync(guest, connectionId, "db.films.deleteMany({})", hub);

            Assert.Equal("Failed", refused.GetProperty("status").GetString());
            Assert.Contains("this connection may only read. Nothing was run.", refused.GetProperty("error").GetString());
        }

        [Fact]
        public async Task A_forgotten_mongodb_connection_comes_back_under_the_same_id()
        {
            using var guest = await _fixture.NewGuestAsync();
            var connectionId = (await ConnectAsync(guest, "/api/demo/connect?serverType=MongoDB")).GetProperty("connectionId").GetString();
            await guest.Client.PostAsync($"/api/databaseConnection/disconnect/{connectionId}", null).ShouldBeAsync(HttpStatusCode.OK);

            var again = await ConnectAsync(guest, $"/api/demo/reconnect/{connectionId}?serverType=MongoDB");

            Assert.Equal(connectionId, again.GetProperty("connectionId").GetString());
            Assert.Equal("MongoDB", again.GetProperty("serverType").GetString());
            await guest.Client.GetAsync($"/api/databaseSchema/databases/{connectionId}").ShouldBeAsync(HttpStatusCode.OK);
        }

        private static async Task<JsonElement> RunAsync(ApiSession guest, string connectionId, string text, HubListener hub)
        {
            var executionId = Guid.NewGuid().ToString();
            await MongoServerFixture.PostExecuteAsync(guest, connectionId, text, executionId, MongoServerFixture.Database).ShouldBeAsync(HttpStatusCode.Accepted);
            return await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(30));
        }

        private static async Task<JsonElement> ConnectAsync(ApiSession guest, string url)
            => await (await guest.Client.PostAsync(url, null).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
    }
}
