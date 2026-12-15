using MDBNavigator.API.Demo;
using MDBNavigator.Accounts.Demo;
using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The demo's contact form: a message goes to the owner by email, nothing is stored.
    [Collection(DemoContactCollection.Name)]
    public class DemoContactTests : IDisposable
    {
        private const string Name = "Ada Lovelace";

        private readonly DemoContactAppFixture _fixture;

        public DemoContactTests(DemoContactAppFixture fixture)
        {
            _fixture = fixture;
            // The tests of a collection run one after the other, so every test starts on a day of its own, with the day's
            // total at 0, whatever the tests before it sent.
            _fixture.Clock.Advance(TimeSpan.FromDays(1));
        }

        public void Dispose()
        {
            _fixture.Delivery.Fail = false;
            _fixture.Captcha.On = false;
        }

        [Fact]
        public async Task A_message_goes_to_the_owner_and_the_reply_goes_to_the_visitor()
        {
            var email = DemoAppFixture.NewEmail();

            var response = await _fixture.ContactAsync(Name, email, "First line\r\nSecond line with <b>bold</b> & more\n\n\tAfter a gap")
                .ShouldBeAsync(HttpStatusCode.NoContent);

            Assert.Equal("", await response.Content.ReadAsStringAsync());
            var sent = await _fixture.Emails.WaitForAsync(DemoAppFixture.OwnerEmail, m => m.TextBody.Contains(email));
            Assert.Equal($"Message from {Name} (MDBNavigator demo)", sent.Subject);
            // Reply-To is the visitor's bare address; From stays the server's own (null = Email:FromAddress).
            Assert.Equal(email, Assert.Single(sent.Headers!).Value);
            Assert.Equal("Reply-To", Assert.Single(sent.Headers!).Key);
            Assert.Null(sent.From);
            Assert.Contains($"{Name} ({email}) wrote:", sent.TextBody);
            Assert.Contains("First line\nSecond line with <b>bold</b> & more\n\n\tAfter a gap", sent.TextBody);
            Assert.Contains("The address isn't confirmed.", sent.TextBody);
            // In the HTML the message is text: encoded, with its line breaks kept as <br>.
            Assert.Contains("First line<br>Second line with &lt;b&gt;bold&lt;/b&gt; &amp; more<br><br>", sent.HtmlBody);
            Assert.DoesNotContain("<b>bold</b>", sent.HtmlBody);
            // The preheader (the hidden line next to the subject in an inbox) is the first sentence, not the message.
            Assert.Contains($"opacity:0;color:#f4f5f7\">{Name} ({email}) wrote:</div>", sent.HtmlBody);
            // Nothing about the visitor in the log, and no one else gets a copy.
            await CapturedEmails.SettleAsync();
            Assert.DoesNotContain(email, _fixture.Logs.Text);
            Assert.DoesNotContain(Name, _fixture.Logs.Text);
            Assert.DoesNotContain("First line", _fixture.Logs.Text);
            Assert.Empty(_fixture.Emails.To(email));
        }

        [Fact]
        public async Task The_name_and_the_message_are_trimmed_and_a_message_of_the_full_length_is_fine()
        {
            var email = DemoAppFixture.NewEmail();
            var message = new string('x', 3999) + "y";

            await _fixture.ContactAsync("  Ada  ", email, $"  {message}  \n").ShouldBeAsync(HttpStatusCode.NoContent);

            var sent = await _fixture.Emails.WaitForAsync(DemoAppFixture.OwnerEmail, m => m.TextBody.Contains(email));
            Assert.Equal("Message from Ada (MDBNavigator demo)", sent.Subject);
            Assert.Contains($"\n\n{message}\n\n", sent.TextBody);
        }

        public static TheoryData<string?, string?, string?, string> BadFields => new()
        {
            { null, "a@example.test", "Hello", "InvalidName" },
            { "", "a@example.test", "Hello", "InvalidName" },
            { "   ", "a@example.test", "Hello", "InvalidName" },
            { new string('n', 101), "a@example.test", "Hello", "InvalidName" },
            { "Ada\u0007", "a@example.test", "Hello", "InvalidName" },
            { "Ada", null, "Hello", "InvalidEmail" },
            { "Ada", "", "Hello", "InvalidEmail" },
            { "Ada", "not an address", "Hello", "InvalidEmail" },
            { "Ada", "@example.test", "Hello", "InvalidEmail" },
            { "Ada", "a@example.test", null, "InvalidMessage" },
            { "Ada", "a@example.test", "", "InvalidMessage" },
            { "Ada", "a@example.test", " \r\n\t ", "InvalidMessage" },
            { "Ada", "a@example.test", new string('x', 4001), "InvalidMessage" },
            { "Ada", "a@example.test", "Bell\u0007 in it", "InvalidMessage" },
            { "Ada", "a@example.test", "Escape\u001b[31m in it", "InvalidMessage" },
            { "Ada", "a@example.test", "Null\0 in it", "InvalidMessage" },
        };

        [Theory]
        [MemberData(nameof(BadFields))]
        public async Task A_bad_field_is_refused_at_its_name(string? name, string? email, string? message, string code)
        {
            var before = OwnerEmailCount();
            var response = await _fixture.ContactAsync(new { name, email, message }).ShouldBeAsync(HttpStatusCode.BadRequest);

            var errors = (await response.JsonAsync()).GetProperty("errors");
            Assert.True(errors.TryGetProperty(code, out var texts), $"No {code} in {errors.GetRawText()}");
            Assert.NotEmpty(texts.EnumerateArray());
            await CapturedEmails.SettleAsync();
            Assert.Equal(before, OwnerEmailCount());
        }

        [Fact]
        public async Task A_message_too_long_has_its_own_error_text()
        {
            var response = await _fixture.ContactAsync(Name, "a@example.test", new string('x', 4001)).ShouldBeAsync(HttpStatusCode.BadRequest);

            var text = (await response.JsonAsync()).GetProperty("errors").GetProperty("InvalidMessage")[0].GetString();
            Assert.Equal("Please write a message (at most 4000 characters).", text);
        }

        [Theory]
        [InlineData("Ada\r\nBcc: attacker@example.test", "a@example.test", "InvalidName")]
        [InlineData("Ada\nBcc: attacker@example.test", "a@example.test", "InvalidName")]
        [InlineData("Ada", "a@example.test\r\nBcc: attacker@example.test", "InvalidEmail")]
        [InlineData("Ada", "a@exam\nple.test", "InvalidEmail")]
        [InlineData("Ada", "a\r@example.test", "InvalidEmail")]
        public async Task A_line_break_in_the_name_or_the_address_never_reaches_a_header(string name, string email, string code)
        {
            var before = OwnerEmailCount();

            var response = await _fixture.ContactAsync(name, email, "Hello").ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.True((await response.JsonAsync()).GetProperty("errors").TryGetProperty(code, out _));
            await CapturedEmails.SettleAsync();
            Assert.Equal(before, OwnerEmailCount());
        }

        [Fact]
        public async Task Typing_mistakes_cost_no_place_in_the_days_total()
        {
            for (var i = 0; i <= DemoContactAppFixture.ContactMessagesPerDay; i++)
            {
                await _fixture.ContactAsync(Name, "not an address", "Hello").ShouldBeAsync(HttpStatusCode.BadRequest);
            }

            await _fixture.ContactAsync(Name, DemoAppFixture.NewEmail(), "Hello").ShouldBeAsync(HttpStatusCode.NoContent);
        }

        [Fact]
        public async Task The_fields_are_checked_before_the_captcha()
        {
            _fixture.Captcha.On = true;

            await _fixture.ContactAsync(Name, "not an address", "Hello").ShouldBeAsync(HttpStatusCode.BadRequest);
        }

        [Fact]
        public async Task Without_a_valid_captcha_token_nothing_is_sent_and_no_place_is_used()
        {
            _fixture.Captcha.On = true;
            var email = DemoAppFixture.NewEmail();
            var before = OwnerEmailCount();

            // More tries than the day has places.
            for (var i = 0; i <= DemoContactAppFixture.ContactMessagesPerDay; i++)
            {
                var none = await _fixture.ContactAsync(Name, email, "Hello").ShouldBeAsync(HttpStatusCode.PreconditionRequired);
                Assert.Equal("Please complete the CAPTCHA.", await none.ErrorMessageAsync());
            }
            await _fixture.ContactAsync(Name, email, "Hello", captchaToken: "wrong").ShouldBeAsync(HttpStatusCode.PreconditionRequired);
            await CapturedEmails.SettleAsync();
            Assert.Equal(before, OwnerEmailCount());

            await _fixture.ContactAsync(Name, email, "Hello", captchaToken: DemoContactAppFixture.GoodCaptchaToken).ShouldBeAsync(HttpStatusCode.NoContent);
            await _fixture.Emails.WaitForAsync(DemoAppFixture.OwnerEmail, m => m.TextBody.Contains(email));
        }

        [Fact]
        public async Task The_day_has_a_total_and_a_new_day_starts_a_new_count()
        {
            for (var i = 0; i < DemoContactAppFixture.ContactMessagesPerDay; i++)
            {
                await _fixture.ContactAsync(Name, DemoAppFixture.NewEmail(), $"Message {i}").ShouldBeAsync(HttpStatusCode.NoContent);
            }
            var last = DemoAppFixture.NewEmail();

            var refused = await _fixture.ContactAsync(Name, last, "One too many").ShouldBeAsync(HttpStatusCode.TooManyRequests);

            Assert.Equal(DemoEndpoints.ContactDailyLimitMessage, await refused.ErrorMessageAsync());
            Assert.DoesNotContain(DemoAppFixture.OwnerEmail, await refused.Content.ReadAsStringAsync());
            await CapturedEmails.SettleAsync();
            Assert.DoesNotContain(_fixture.Emails.To(DemoAppFixture.OwnerEmail), m => m.TextBody.Contains(last));

            _fixture.Clock.Advance(TimeSpan.FromDays(1));
            await _fixture.ContactAsync(Name, last, "A new day").ShouldBeAsync(HttpStatusCode.NoContent);
            await _fixture.Emails.WaitForAsync(DemoAppFixture.OwnerEmail, m => m.TextBody.Contains(last));
        }

        [Fact]
        public async Task A_failed_delivery_gives_503_and_the_place_back()
        {
            _fixture.Delivery.Fail = true;
            var email = DemoAppFixture.NewEmail();

            // More failures than the day has places: each one must have given its place back.
            for (var i = 0; i <= DemoContactAppFixture.ContactMessagesPerDay; i++)
            {
                var failed = await _fixture.ContactAsync(Name, email, "Please read this").ShouldBeAsync(HttpStatusCode.ServiceUnavailable);
                Assert.Equal(DemoEndpoints.ContactFailedMessage, await failed.ErrorMessageAsync());
                // Not even in an error does the owner's address go to the browser.
                Assert.DoesNotContain(DemoAppFixture.OwnerEmail, await failed.Content.ReadAsStringAsync());
            }

            // The log says that it failed and why in a word (the exception's type), not what the server answered.
            Assert.Contains("Sending the demo contact email failed (InvalidOperationException)", _fixture.Logs.Text);
            Assert.DoesNotContain("refused", _fixture.Logs.Text);
            Assert.DoesNotContain(DemoAppFixture.OwnerEmail, _fixture.Logs.Text);
            Assert.DoesNotContain(email, _fixture.Logs.Text);
            Assert.DoesNotContain("Please read this", _fixture.Logs.Text);

            _fixture.Delivery.Fail = false;
            await _fixture.ContactAsync(Name, email, "Please read this").ShouldBeAsync(HttpStatusCode.NoContent);
            await _fixture.Emails.WaitForAsync(DemoAppFixture.OwnerEmail, m => m.TextBody.Contains(email));
        }

        [Fact]
        public async Task A_visitor_who_closes_the_page_gives_the_place_back()
        {
            var contact = _fixture.Factory.Services.GetRequiredService<DemoContact>();

            // The delivery of this fixture notices a token that was cancelled, as an SMTP connection does.
            for (var i = 0; i <= DemoContactAppFixture.ContactMessagesPerDay; i++)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => contact.SendAsync(Name, "a@example.test", "Hello", new CancellationToken(canceled: true)));
            }

            await _fixture.ContactAsync(Name, DemoAppFixture.NewEmail(), "Hello").ShouldBeAsync(HttpStatusCode.NoContent);
        }

        private int OwnerEmailCount() => _fixture.Emails.To(DemoAppFixture.OwnerEmail).Count;
    }
}
