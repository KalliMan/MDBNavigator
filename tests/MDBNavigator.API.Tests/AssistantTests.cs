using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The AI assistant with two providers set up (Primary, Secondary) whose network is a fake. The sample objects come
    // from AppFixture's SampleSchema.
    [Collection(AssistantCollection.Name)]
    public class AssistantTests
    {
        private readonly AssistantAppFixture _fixture;

        public AssistantTests(AssistantAppFixture fixture)
        {
            _fixture = fixture;
            _fixture.Handler.Reset();
        }

        private FakeAssistantHandler Providers => _fixture.Handler;

        private static Task<HttpResponseMessage> AskAsync(ApiSession session, string connectionId, object body)
            => session.Client.PostAsJsonAsync($"/api/assistant/{connectionId}", body);

        private static object Write(string question = "all the items") => new { database = AppFixture.Database, task = "Write", question };

        private async Task<(ApiSession Session, string ConnectionId)> ConnectedUserAsync()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            return (session, await session.ConnectAsync());
        }

        [Fact]
        public async Task Settings_name_the_providers_in_order()
        {
            using var client = _fixture.CreateAnonymousClient();

            var settings = await (await client.GetAsync("/api/auth/settings").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(["Primary", "Secondary"], settings.GetProperty("assistant").GetProperty("providers").EnumerateArray().Select(p => p.GetString()));
        }

        [Fact]
        public async Task Write_returns_the_sql_and_the_notes_from_the_first_provider()
        {
            var (session, connectionId) = await ConnectedUserAsync();
            using var signedIn = session;

            var answer = await (await AskAsync(session, connectionId, Write("every item with its name")).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal("select id, name from smoke_items;", answer.GetProperty("sql").GetString());
            Assert.Equal("Lists the items.", answer.GetProperty("text").GetString());
            Assert.Equal("Primary", answer.GetProperty("provider").GetString());
            Assert.False(answer.GetProperty("schemaTruncated").GetBoolean());
        }

        [Fact]
        public async Task The_provider_gets_the_chat_request_with_the_schema_and_the_question_and_its_key()
        {
            var (session, connectionId) = await ConnectedUserAsync();
            using var signedIn = session;

            await AskAsync(session, connectionId, Write("every item with its name")).ShouldBeAsync(HttpStatusCode.OK);

            var sent = Assert.Single(Providers.Requests);
            Assert.Equal("https://primary.example.test/v1/chat/completions", sent.Uri.ToString());
            Assert.Equal("Bearer k1", sent.Authorization);
            Assert.Equal("m1", sent.Body.GetProperty("model").GetString());
            Assert.Equal(2000, sent.Body.GetProperty("max_tokens").GetInt32());
            Assert.False(sent.Body.TryGetProperty("reasoning_effort", out _), "No ReasoningEffort is set, so none is sent.");
            Assert.Contains("smoke_items(id integer", sent.UserMessage);
            Assert.Contains("every item with its name", sent.UserMessage);
            // Names and types only: nothing from the rows ('two' and 'x' are in the sample data).
            Assert.DoesNotContain("'two'", sent.UserMessage);
        }

        [Fact]
        public async Task Explain_returns_text_and_no_sql()
        {
            Providers.Answer(FakeAssistantHandler.PrimaryHost, "Returns every item.\n- Reads smoke_items");
            var (session, connectionId) = await ConnectedUserAsync();
            using var signedIn = session;

            var answer = await (await AskAsync(session, connectionId,
                new { database = AppFixture.Database, task = "Explain", sql = "select * from smoke_items" }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(JsonValueKind.Null, answer.GetProperty("sql").ValueKind);
            Assert.Equal("Returns every item.\n- Reads smoke_items", answer.GetProperty("text").GetString());
            Assert.Contains("select * from smoke_items", Assert.Single(Providers.Requests).UserMessage);
        }

        [Fact]
        public async Task Fix_sends_the_error_and_returns_the_corrected_sql()
        {
            Providers.Answer(FakeAssistantHandler.PrimaryHost, "```sql\nselect name from smoke_items\n```\nThe column is called name.");
            var (session, connectionId) = await ConnectedUserAsync();
            using var signedIn = session;

            var answer = await (await AskAsync(session, connectionId, new
            {
                database = AppFixture.Database,
                task = "Fix",
                sql = "select nam from smoke_items",
                error = "column \"nam\" does not exist"
            }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal("select name from smoke_items", answer.GetProperty("sql").GetString());
            var message = Assert.Single(Providers.Requests).UserMessage;
            Assert.Contains("select nam from smoke_items", message);
            Assert.Contains("column \"nam\" does not exist", message);
        }

        [Fact]
        public async Task A_request_that_is_not_valid_is_a_bad_request_and_asks_no_provider()
        {
            var (session, connectionId) = await ConnectedUserAsync();
            using var signedIn = session;

            var bodies = new object[]
            {
                new { database = AppFixture.Database, task = "Write", question = " " },
                new { database = AppFixture.Database, task = "Write", question = new string('x', 2001) },
                new { database = AppFixture.Database, task = "Explain", sql = "" },
                new { database = AppFixture.Database, task = "Fix", sql = "select 1" },
                new { database = AppFixture.Database, task = "Fix", sql = "select 1", error = new string('x', 4001) },
                new { database = "", task = "Write", question = "x" },
                new { database = AppFixture.Database, task = "Delete", question = "x" },
            };
            foreach (var body in bodies)
            {
                await AskAsync(session, connectionId, body).ShouldBeAsync(HttpStatusCode.BadRequest);
            }

            Assert.Empty(Providers.Requests);
        }

        [Fact]
        public async Task A_provider_that_answers_429_hands_over_to_the_next_and_is_left_alone_until_its_wait_is_over()
        {
            Providers.Answer(FakeAssistantHandler.PrimaryHost, () =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                return response;
            });
            var (session, connectionId) = await ConnectedUserAsync();
            using var signedIn = session;

            var first = await (await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var second = await (await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal("Secondary", first.GetProperty("provider").GetString());
            Assert.Equal("Secondary", second.GetProperty("provider").GetString());
            // Primary was asked once; the second request skipped it. Secondary has no key, so no Authorization header.
            Assert.Equal([FakeAssistantHandler.PrimaryHost, FakeAssistantHandler.SecondaryHost, FakeAssistantHandler.SecondaryHost],
                Providers.Requests.Select(r => r.Host));
            Assert.All(Providers.Requests.Where(r => r.Host == FakeAssistantHandler.SecondaryHost), r => Assert.Null(r.Authorization));

            // The wait was one second. Moved past, so the next tests find Primary available again.
            _fixture.Clock.Advance(TimeSpan.FromSeconds(2));
            Providers.Reset();
            var third = await (await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal("Primary", third.GetProperty("provider").GetString());
        }

        [Fact]
        public async Task A_provider_that_cannot_be_reached_or_gives_no_content_hands_over_to_the_next()
        {
            Providers.Unreachable(FakeAssistantHandler.PrimaryHost);
            var (session, connectionId) = await ConnectedUserAsync();
            using var signedIn = session;

            var unreachable = await (await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal("Secondary", unreachable.GetProperty("provider").GetString());

            // All tokens spent on reasoning: 200, but content null.
            Providers.Answer(FakeAssistantHandler.PrimaryHost, () => FakeAssistantHandler.Json(HttpStatusCode.OK,
                new { choices = new[] { new { message = new { role = "assistant", content = (string?)null } } } }));
            var empty = await (await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal("Secondary", empty.GetProperty("provider").GetString());
        }

        [Fact]
        public async Task When_no_provider_answers_it_is_503_and_costs_the_user_nothing()
        {
            Providers.Answer(FakeAssistantHandler.PrimaryHost, () => new HttpResponseMessage(HttpStatusCode.InternalServerError));
            Providers.Unreachable(FakeAssistantHandler.SecondaryHost);
            var (session, connectionId) = await ConnectedUserAsync();
            using var signedIn = session;

            // More failed requests than the daily allowance: none of them may count.
            for (var i = 0; i < AssistantAppFixture.RequestsPerUserPerDay + 2; i++)
            {
                await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.ServiceUnavailable);
            }

            Providers.Reset();
            for (var i = 0; i < AssistantAppFixture.RequestsPerUserPerDay; i++)
            {
                await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.OK);
            }
        }

        [Fact]
        public async Task A_cut_off_answer_says_so_and_no_other_provider_is_asked()
        {
            Providers.Answer(FakeAssistantHandler.PrimaryHost, () => FakeAssistantHandler.Completion("```sql\nselect id", "length"));
            var (session, connectionId) = await ConnectedUserAsync();
            using var signedIn = session;

            var answer = await (await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(answer.GetProperty("cutOff").GetBoolean());
            Assert.Equal(JsonValueKind.Null, answer.GetProperty("sql").ValueKind);
            Assert.Single(Providers.Requests);

            Providers.Answer(FakeAssistantHandler.PrimaryHost, () => FakeAssistantHandler.Completion("```sql\nselect 1\n```", "stop"));
            var finished = await (await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.False(finished.TryGetProperty("cutOff", out _));
        }

        [Fact]
        public async Task The_daily_allowance_of_a_user_ends_in_429_with_retry_after()
        {
            var (session, connectionId) = await ConnectedUserAsync();
            using var signedIn = session;

            for (var i = 0; i < AssistantAppFixture.RequestsPerUserPerDay; i++)
            {
                await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.OK);
            }
            var refused = await AskAsync(session, connectionId, Write()).ShouldBeAsync(HttpStatusCode.TooManyRequests);

            Assert.Contains("AI requests", await refused.ErrorMessageAsync());
            Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero, "Retry-After says when the allowance is back.");
            Assert.Equal(AssistantAppFixture.RequestsPerUserPerDay, Providers.Requests.Count);

            // Another user has an allowance of their own.
            var (other, otherConnectionId) = await ConnectedUserAsync();
            using var otherSignedIn = other;
            await AskAsync(other, otherConnectionId, Write()).ShouldBeAsync(HttpStatusCode.OK);
        }

        [Fact]
        public async Task An_unknown_connection_is_a_bad_request_with_the_not_connected_code()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await AskAsync(session, Guid.NewGuid().ToString(), Write()).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("NotConnected", (await response.JsonAsync()).GetProperty("code").GetString());
            Assert.Empty(Providers.Requests);
        }
    }
}
