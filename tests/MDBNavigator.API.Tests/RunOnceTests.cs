using MDBNavigator.API.Filters;
using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // A browser may send a POST again by itself when the connection drops before the answer. With the same key it must not
    // run twice (RunOnceAttribute).
    [Collection(ApiCollection.Name)]
    public class RunOnceTests
    {
        private const string Table = "create table @T (id int generated always as identity primary key, name text);";

        private readonly AppFixture _fixture;

        public RunOnceTests(AppFixture fixture) => _fixture = fixture;

        private sealed record Env(ApiSession Session, string ConnectionId, HubListener Hub, string Table) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                await Hub.DisposeAsync();
                Session.Dispose();
            }

            public Task<HttpResponseMessage> AddRowAsync(string? key, string column = "name", CancellationToken ct = default)
                => PostAsync($"/api/tableData/apply/{ConnectionId}", new
                {
                    database = AppFixture.Database,
                    schema = "public",
                    table = Table,
                    changes = new[] { new { kind = "Insert", key = (string[]?)null, cells = new[] { new { column, value = "one", original = (string?)null } } } }
                }, key, ct);

            public Task<HttpResponseMessage> PostAsync(string path, object body, string? key, CancellationToken ct = default)
            {
                var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
                if (key is not null)
                {
                    request.Headers.Add(RunOnceFilter.HeaderName, key);
                }
                return Session.Client.SendAsync(request, ct);
            }

            public async Task<int> CountAsync()
            {
                var response = await Session.Client.PostAsJsonAsync($"/api/tableData/rows/{ConnectionId}",
                    new { database = AppFixture.Database, schema = "public", table = Table, filter = (string?)null }).ShouldBeAsync(HttpStatusCode.OK);
                return (await response.JsonAsync()).GetProperty("rows").GetArrayLength();
            }
        }

        private async Task<Env> NewEnvAsync(string script = Table)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            var connectionId = await session.ConnectAsync();
            var hub = await session.ListenAsync();
            var table = $"once_{Guid.NewGuid():N}";
            var run = await session.RunAsync(connectionId, script.Replace("@T", table), hub);
            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            return new Env(session, connectionId, hub, table);
        }

        private static string NewKey() => Guid.NewGuid().ToString();

        [Fact]
        public async Task The_same_request_again_gets_the_first_answer_and_changes_nothing()
        {
            await using var env = await NewEnvAsync();
            var key = NewKey();

            var first = await (await env.AddRowAsync(key).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var again = await (await env.AddRowAsync(key).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(first.GetProperty("applied").GetBoolean());
            Assert.Equal(first.GetRawText(), again.GetRawText());
            Assert.Equal(1, await env.CountAsync());
        }

        [Fact]
        public async Task Another_key_or_none_runs()
        {
            await using var env = await NewEnvAsync();

            foreach (var key in new[] { NewKey(), NewKey(), null, null })
            {
                await env.AddRowAsync(key).ShouldBeAsync(HttpStatusCode.OK);
            }

            Assert.Equal(4, await env.CountAsync());
        }

        [Fact]
        public async Task A_request_that_comes_while_the_first_one_runs_waits_for_its_answer()
        {
            await using var env = await NewEnvAsync(Table + SlowInsert(seconds: 1));
            var key = NewKey();

            var answers = await Task.WhenAll(env.AddRowAsync(key).ShouldBeAsync(HttpStatusCode.OK), env.AddRowAsync(key).ShouldBeAsync(HttpStatusCode.OK));

            foreach (var answer in answers)
            {
                Assert.True((await answer.JsonAsync()).GetProperty("applied").GetBoolean());
            }
            Assert.Equal(1, await env.CountAsync());
        }

        // Nobody waited for the first answer, so it isn't known how far the work came. It isn't run again either.
        [Fact]
        public async Task After_a_request_whose_client_went_away_the_outcome_is_unknown()
        {
            await using var env = await NewEnvAsync(Table + SlowInsert(seconds: 3));
            var key = NewKey();
            using var leave = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.AddRowAsync(key, ct: leave.Token));

            var again = await env.AddRowAsync(key).ShouldBeAsync(HttpStatusCode.ServiceUnavailable);

            Assert.Equal(RunOnceFilter.UnknownMessage, (await again.JsonAsync()).GetProperty("message").GetString());
            Assert.Equal(0, await env.CountAsync());
        }

        [Fact]
        public async Task An_error_is_answered_again_as_it_was()
        {
            await using var env = await NewEnvAsync();
            var key = NewKey();

            var first = await env.AddRowAsync(key, column: "nope").ShouldBeAsync(HttpStatusCode.BadRequest);
            var again = await env.AddRowAsync(key, column: "nope").ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal((await first.JsonAsync()).GetProperty("message").GetString(), (await again.JsonAsync()).GetProperty("message").GetString());
        }

        [Fact]
        public async Task A_key_counts_for_its_own_session_only()
        {
            await using var one = await NewEnvAsync();
            await using var other = await NewEnvAsync();
            var key = NewKey();

            await one.AddRowAsync(key).ShouldBeAsync(HttpStatusCode.OK);
            await other.AddRowAsync(key).ShouldBeAsync(HttpStatusCode.OK);

            Assert.Equal(1, await one.CountAsync());
            Assert.Equal(1, await other.CountAsync());
        }

        [Fact]
        public async Task A_script_sent_twice_runs_once()
        {
            await using var env = await NewEnvAsync();
            var key = NewKey();
            var run = new { connectionId = env.ConnectionId, executionId = NewKey(), databaseName = AppFixture.Database, cmdQuery = $"insert into {env.Table} (name) values ('one')" };

            await env.PostAsync("/api/databaseCommand", run, key).ShouldBeAsync(HttpStatusCode.Accepted);
            await env.PostAsync("/api/databaseCommand", run, key).ShouldBeAsync(HttpStatusCode.Accepted);
            // A second run of the same script would have started by now: this one waits behind it or runs after it.
            await env.Session.RunAsync(env.ConnectionId, "select pg_sleep(1)", env.Hub);

            Assert.Equal(1, await env.CountAsync());
        }

        [Fact]
        public async Task A_key_that_is_too_long_is_refused()
        {
            await using var env = await NewEnvAsync();

            await env.AddRowAsync(new string('k', RunOnceFilter.KeyMaxLength + 1)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal(0, await env.CountAsync());
        }

        private static string SlowInsert(int seconds)
            => $" create function @T_slow() returns trigger language plpgsql as 'begin perform pg_sleep({seconds}); return new; end';"
                + " create trigger t before insert on @T for each row execute function @T_slow();";
    }
}
