using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The browser tells an expired connection (the server restarted, or the connection sat unused) from every other
    // error by a code, not by the message text.
    [Collection(ApiCollection.Name)]
    public class NotConnectedTests
    {
        private readonly AppFixture _fixture;

        public NotConnectedTests(AppFixture fixture) => _fixture = fixture;

        private static async Task AssertNotConnectedAsync(HttpResponseMessage response, string connectionId)
        {
            var body = await response.JsonAsync();
            Assert.Equal("NotConnected", body.GetProperty("code").GetString());
            Assert.Equal(connectionId, body.GetProperty("connectionId").GetString());
            Assert.Equal("Not Connected! Please reconnect.", body.GetProperty("message").GetString());
        }

        [Fact]
        public async Task A_connection_that_was_never_made_answers_with_the_code_and_its_id()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = Guid.NewGuid().ToString();

            var response = await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database=postgres")
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            await AssertNotConnectedAsync(response, connectionId);
        }

        [Fact]
        public async Task A_disconnected_connection_answers_with_the_code_and_its_id()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await session.Client.PostAsync($"/api/databaseConnection/disconnect/{connectionId}", content: null).ShouldBeAsync(HttpStatusCode.OK);

            var response = await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database=postgres")
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            await AssertNotConnectedAsync(response, connectionId);
        }

        [Fact]
        public async Task Other_errors_have_no_code_and_no_connection_id()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var notFound = await session.Client.GetAsync($"/api/savedConnections/{Guid.NewGuid()}").ShouldBeAsync(HttpStatusCode.NotFound);
            var invalid = await session.Client.PostAsJsonAsync("/api/savedConnections", new
            {
                name = "",
                serverType = "PostgreSQL",
                serverName = _fixture.PgHost,
                port = _fixture.PgPort,
                databaseName = AppFixture.Database,
                userName = AppFixture.PgUser,
                color = (string?)null,
                rememberPassword = false,
                password = (string?)null
            }).ShouldBeAsync(HttpStatusCode.BadRequest);

            foreach (var response in new[] { notFound, invalid })
            {
                var body = await response.JsonAsync();
                Assert.False(body.TryGetProperty("code", out _));
                Assert.False(body.TryGetProperty("connectionId", out _));
                Assert.True(body.TryGetProperty("message", out _));
            }
        }

        [Fact]
        public async Task A_run_on_an_unknown_connection_finishes_with_the_code()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(Guid.NewGuid().ToString(), "select 1", hub);

            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.Equal("NotConnected", run.Finished.GetProperty("errorCode").GetString());
        }

        [Fact]
        public async Task A_run_that_fails_for_another_reason_has_no_code()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId, "select 1/0", hub);

            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, run.Finished.GetProperty("errorCode").ValueKind);
        }
    }
}
