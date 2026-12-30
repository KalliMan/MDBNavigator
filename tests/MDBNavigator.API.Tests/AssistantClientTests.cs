using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Workbench.Application.Assistant;
using MDBNavigator.Workbench.Infrastructure.Assistant;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The client alone, with a fake network: what it makes of finish_reason, and the limits of one call. No Docker.
    public class AssistantClientTests
    {
        private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
        }

        private static (OpenAiCompatibleAssistantClient Client, FakeAssistantHandler Handler) Client()
        {
            var handler = new FakeAssistantHandler();
            var options = new AssistantOptions
            {
                Providers =
                [
                    new AssistantProviderOptions { Name = "Primary", BaseUrl = $"https://{FakeAssistantHandler.PrimaryHost}/v1", Model = "m1" },
                    new AssistantProviderOptions { Name = "Secondary", BaseUrl = $"https://{FakeAssistantHandler.SecondaryHost}/v1", Model = "m2" }
                ]
            };
            return (new OpenAiCompatibleAssistantClient(options, new Factory(handler), TimeProvider.System,
                NullLogger<OpenAiCompatibleAssistantClient>.Instance), handler);
        }

        private static readonly AssistantPrompt Prompt = new("system", "user");

        [Theory]
        [InlineData("stop", false, true)]
        [InlineData("length", true, false)]
        [InlineData("tool_calls", false, false)]
        [InlineData(null, false, false)]
        public async Task The_finish_reason_says_whether_the_answer_is_whole(string? reason, bool cutOff, bool finished)
        {
            var (client, handler) = Client();
            handler.Answer(FakeAssistantHandler.PrimaryHost, () => FakeAssistantHandler.Completion("text", reason));

            var completion = await client.Complete(Prompt, CancellationToken.None);

            Assert.Equal(("text", cutOff, finished), (completion.Content, completion.CutOff, completion.IsFinished));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("  ")]
        public async Task Cut_off_without_content_is_an_answer_and_no_other_provider_is_asked(string? content)
        {
            var (client, handler) = Client();
            handler.Answer(FakeAssistantHandler.PrimaryHost, () => FakeAssistantHandler.Json(HttpStatusCode.OK,
                new { choices = new[] { new { message = new { role = "assistant", content }, finish_reason = "length" } } }));

            var completion = await client.Complete(Prompt, CancellationToken.None);

            Assert.Equal(("", "Primary", true), (completion.Content, completion.Provider, completion.CutOff));
            Assert.Single(handler.Requests);
        }

        [Theory]
        [InlineData(false, true, true)]
        [InlineData(true, true, true)]
        [InlineData(true, false, false)]
        public async Task The_last_provider_asked_says_whether_the_time_was_up(bool primaryTimesOut, bool secondaryTimesOut, bool timedOut)
        {
            var (client, handler) = Client();
            // What HttpClient throws when the attempt's time is up.
            static HttpResponseMessage TimeUp() => throw new TaskCanceledException();
            static HttpResponseMessage Fails() => new(HttpStatusCode.InternalServerError);
            handler.Answer(FakeAssistantHandler.PrimaryHost, primaryTimesOut ? TimeUp : Fails);
            handler.Answer(FakeAssistantHandler.SecondaryHost, secondaryTimesOut ? TimeUp : Fails);

            var exception = await Assert.ThrowsAsync<AssistantUnavailableException>(() => client.Complete(Prompt, CancellationToken.None));

            Assert.Equal(timedOut, exception.TimedOut);
        }

        [Fact]
        public async Task The_limits_of_a_call_take_the_place_of_the_settings()
        {
            var (client, handler) = Client();

            await client.Complete(Prompt, CancellationToken.None);
            await client.Complete(Prompt, CancellationToken.None, new AssistantCallLimits(10000, 120));

            Assert.Equal([2000, 10000], handler.Requests.Select(r => r.Body.GetProperty("max_tokens").GetInt32()));
        }
    }
}
