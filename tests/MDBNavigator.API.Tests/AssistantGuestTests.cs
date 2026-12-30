using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // The AI assistant for a guest of the demo.
    public sealed class AssistantGuestTests : IClassFixture<AssistantDemoAppFixture>
    {
        private readonly AssistantDemoAppFixture _fixture;

        public AssistantGuestTests(AssistantDemoAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_guest_can_ask_about_a_plan_within_the_guests_allowance()
        {
            using var guest = await _fixture.NewGuestAsync();
            var connected = await (await guest.Client.PostAsync("/api/demo/connect", null).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var url = $"/api/assistant/{connected.GetProperty("connectionId").GetString()}";
            var body = new { database = AppFixture.Database, task = "ExplainPlan", sql = "select * from smoke_items", plan = "Seq Scan on smoke_items" };

            for (var i = 0; i < AssistantDemoAppFixture.GuestRequestsPerDay; i++)
            {
                await guest.Client.PostAsJsonAsync(url, body).ShouldBeAsync(HttpStatusCode.OK);
            }
            await guest.Client.PostAsJsonAsync(url, body).ShouldBeAsync(HttpStatusCode.TooManyRequests);

            Assert.Equal(AssistantDemoAppFixture.GuestRequestsPerDay, _fixture.Handler.Requests.Count);
            Assert.All(_fixture.Handler.Requests, sent => Assert.Contains("Indexes:\npublic.smoke_items: primary key smoke_items_pkey (id)", sent.UserMessage));
        }
    }
}
