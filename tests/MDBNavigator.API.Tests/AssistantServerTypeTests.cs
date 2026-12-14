using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The assistant names the connection's database type in its prompt. The network of the AI providers is a fake.
    [Collection(AssistantCollection.Name)]
    public class AssistantServerTypeTests
    {
        private readonly AssistantAppFixture _fixture;

        public AssistantServerTypeTests(AssistantAppFixture fixture)
        {
            _fixture = fixture;
            _fixture.Handler.Reset();
        }

        [Fact]
        public async Task The_prompt_names_the_connections_database_type()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();

            await session.Client.PostAsJsonAsync($"/api/assistant/{connectionId}",
                new { database = AppFixture.Database, task = "Write", question = "all the items" }).ShouldBeAsync(HttpStatusCode.OK);

            var sent = Assert.Single(_fixture.Handler.Requests);
            var system = sent.Body.GetProperty("messages")[0].GetProperty("content").GetString();
            Assert.Contains("The database is PostgreSQL.", system);
        }
    }
}
