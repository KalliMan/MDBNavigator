using MDBNavigator.API.Tests.Infrastructure;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The contact form's limit for one IP address, on top of the day's total (DemoContactTests).
    [Collection(DemoContactLimitCollection.Name)]
    public class DemoContactLimitTests
    {
        private readonly DemoContactLimitAppFixture _fixture;

        public DemoContactLimitTests(DemoContactLimitAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task One_address_can_send_only_so_many_messages_an_hour()
        {
            var emails = new List<string>();
            for (var i = 0; i < DemoContactLimitAppFixture.ContactMessagesPerIpPerHour; i++)
            {
                emails.Add(DemoAppFixture.NewEmail());
                await _fixture.ContactAsync("Ada Lovelace", emails[i], "Hello").ShouldBeAsync(HttpStatusCode.NoContent);
            }
            var refusedEmail = DemoAppFixture.NewEmail();

            var refused = await _fixture.ContactAsync("Ada Lovelace", refusedEmail, "Hello").ShouldBeAsync(HttpStatusCode.TooManyRequests);

            Assert.True(refused.Headers.Contains("Retry-After"));
            Assert.StartsWith("Too many requests.", await refused.ErrorMessageAsync());
            foreach (var email in emails)
            {
                await _fixture.Emails.WaitForAsync(DemoAppFixture.OwnerEmail, m => m.TextBody.Contains(email));
            }
            await CapturedEmails.SettleAsync();
            Assert.DoesNotContain(_fixture.Emails.To(DemoAppFixture.OwnerEmail), m => m.TextBody.Contains(refusedEmail));
        }
    }
}
