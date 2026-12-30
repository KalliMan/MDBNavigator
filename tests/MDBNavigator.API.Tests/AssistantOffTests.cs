using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The assistant is off unless a provider is configured: the UI is told so, and the route answers 404.
    [Collection(ApiCollection.Name)]
    public class AssistantOffTests
    {
        private readonly AppFixture _fixture;

        public AssistantOffTests(AppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task Settings_have_no_assistant()
        {
            using var client = _fixture.CreateAnonymousClient();

            var settings = await (await client.GetAsync("/api/auth/settings").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(JsonValueKind.Null, settings.GetProperty("assistant").ValueKind);
        }

        [Fact]
        public async Task Asking_is_not_found_even_before_a_database_is_opened()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            await session.Client.PostAsJsonAsync($"/api/assistant/{Guid.NewGuid()}",
                new { database = AppFixture.Database, task = "Write", question = "all the items" }).ShouldBeAsync(HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task Converting_is_not_found_too()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var place = new ConversionCalls.Place(Guid.NewGuid().ToString(), AppFixture.Database, "public", "v");

            foreach (var route in new[] { "check", "convert" })
            {
                await session.Client.PostAsJsonAsync($"/api/objectConversion/{route}", ConversionCalls.Body(place, place, "View"))
                    .ShouldBeAsync(HttpStatusCode.NotFound);
            }
        }
    }
}
