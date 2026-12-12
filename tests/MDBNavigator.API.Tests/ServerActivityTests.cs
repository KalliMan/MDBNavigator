using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The activity endpoints read and signal the sessions of the test container's PostgreSQL. Each fact signs in a fresh
    // user. A run that sleeps is always cancelled through its own execution id at the end, so no session or lock
    // outlives its test (the facts of this collection run one after the other).
    [Collection(ApiCollection.Name)]
    public class ServerActivityTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan CancelTimeout = TimeSpan.FromSeconds(15);

        private readonly AppFixture _fixture;

        public ServerActivityTests(AppFixture fixture) => _fixture = fixture;

        // Starts a sleeping run, marked by a string in its text so the facts find their own session among any others.
        private static async Task<(string ExecutionId, string Marker)> StartSleepAsync(ApiSession session, string connectionId, HubListener hub)
        {
            var marker = $"activity-test-{Guid.NewGuid():N}";
            var executionId = Guid.NewGuid().ToString();
            await session.PostExecuteAsync(connectionId, $"select pg_sleep(30), '{marker}'", executionId).ShouldBeAsync(HttpStatusCode.Accepted);
            await hub.WaitForStatementStartedAsync(executionId, Timeout);
            return (executionId, marker);
        }

        // The statement starts a moment after StatementStarted, so the session is looked for until it shows.
        private static async Task<JsonElement> WaitForSessionAsync(ApiSession session, string connectionId, string marker)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (true)
            {
                var sessions = (await (await session.Client.GetAsync($"/api/serverActivity/sessions/{connectionId}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync())
                    .GetProperty("sessions");
                foreach (var found in sessions.EnumerateArray())
                {
                    if ((found.GetProperty("query").GetString() ?? "").Contains(marker) && found.GetProperty("state").GetString() == "active")
                    {
                        return found;
                    }
                }

                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException($"No active session running '{marker}' in the session list.");
                }

                await Task.Delay(200);
            }
        }

        private static Task CancelRunAsync(ApiSession session, string executionId)
            => session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null);

        private static Task<HttpResponseMessage> PostAsync(ApiSession session, string action, string connectionId, int pid)
            => session.Client.PostAsJsonAsync($"/api/serverActivity/{action}/{connectionId}", new { pid });

        [Fact]
        public async Task Sessions_lists_a_running_query_but_not_the_request_itself()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();
            var (executionId, marker) = await StartSleepAsync(session, connectionId, hub);

            try
            {
                var found = await WaitForSessionAsync(session, connectionId, marker);

                Assert.Contains("pg_sleep", found.GetProperty("query").GetString());
                Assert.Equal("active", found.GetProperty("state").GetString());
                Assert.True(found.GetProperty("pid").GetInt32() > 0);
                Assert.Equal(AppFixture.PgUser, found.GetProperty("userName").GetString());
                // The app names its sessions to the server, so they can be told from others.
                Assert.Equal("MDBNavigator", found.GetProperty("applicationName").GetString());

                // The list's own connection would always show itself running the list query, so it is left out.
                var all = await (await session.Client.GetAsync($"/api/serverActivity/sessions/{connectionId}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.DoesNotContain(all.GetProperty("sessions").EnumerateArray(),
                    s => (s.GetProperty("query").GetString() ?? "").Contains("pg_stat_activity"));
            }
            finally
            {
                await CancelRunAsync(session, executionId);
            }

            await hub.WaitForFinishedAsync(executionId, CancelTimeout);
        }

        [Fact]
        public async Task Cancel_stops_the_query_of_another_session()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();
            var (executionId, marker) = await StartSleepAsync(session, connectionId, hub);

            try
            {
                var pid = (await WaitForSessionAsync(session, connectionId, marker)).GetProperty("pid").GetInt32();

                var response = await PostAsync(session, "cancel", connectionId, pid).ShouldBeAsync(HttpStatusCode.OK);

                Assert.True((await response.JsonAsync()).GetProperty("done").GetBoolean());
                // Cancelled from outside, the run is not "Cancelled" (that is the app's own cancel): the server's error is its outcome.
                var finished = await hub.WaitForFinishedAsync(executionId, CancelTimeout);
                Assert.Equal("Failed", finished.GetProperty("status").GetString());
                Assert.Contains("canceling statement", finished.GetProperty("error").GetString());
            }
            finally
            {
                await CancelRunAsync(session, executionId);
            }
        }

        [Fact]
        public async Task Cancel_of_a_session_that_is_gone_is_not_an_error()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();

            var response = await PostAsync(session, "cancel", connectionId, int.MaxValue).ShouldBeAsync(HttpStatusCode.OK);

            Assert.False((await response.JsonAsync()).GetProperty("done").GetBoolean());
        }

        [Fact]
        public async Task A_pid_of_zero_is_refused()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();

            await PostAsync(session, "cancel", connectionId, 0).ShouldBeAsync(HttpStatusCode.BadRequest);
            await PostAsync(session, "terminate", connectionId, 0).ShouldBeAsync(HttpStatusCode.BadRequest);
        }

        [Fact]
        public async Task Terminate_ends_the_session_of_a_running_query()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();
            var (executionId, marker) = await StartSleepAsync(session, connectionId, hub);

            try
            {
                var pid = (await WaitForSessionAsync(session, connectionId, marker)).GetProperty("pid").GetInt32();

                var response = await PostAsync(session, "terminate", connectionId, pid).ShouldBeAsync(HttpStatusCode.OK);

                Assert.True((await response.JsonAsync()).GetProperty("done").GetBoolean());
                var finished = await hub.WaitForFinishedAsync(executionId, CancelTimeout);
                Assert.Equal("Failed", finished.GetProperty("status").GetString());
            }
            finally
            {
                await CancelRunAsync(session, executionId);
            }
        }

        [Fact]
        public async Task Locks_lists_a_lock_that_a_running_script_holds()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var empty = await session.Client.GetAsync($"/api/serverActivity/locks/{connectionId}").ShouldBeAsync(HttpStatusCode.OK);
            Assert.Equal(JsonValueKind.Array, (await empty.JsonAsync()).GetProperty("locks").ValueKind);

            var executionId = Guid.NewGuid().ToString();
            await session.PostExecuteAsync(connectionId, "begin; lock table smoke_items in access exclusive mode; select pg_sleep(30);", executionId)
                .ShouldBeAsync(HttpStatusCode.Accepted);
            await hub.WaitForStatementStartedAsync(executionId, Timeout);

            try
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
                while (true)
                {
                    var locks = (await (await session.Client.GetAsync($"/api/serverActivity/locks/{connectionId}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync())
                        .GetProperty("locks");
                    if (locks.EnumerateArray().Any(l =>
                        l.GetProperty("mode").GetString() == "AccessExclusiveLock"
                        && l.GetProperty("granted").GetBoolean()
                        && l.GetProperty("relation").GetString() == "public.smoke_items"))
                    {
                        break;
                    }

                    Assert.True(DateTime.UtcNow < deadline, "No granted AccessExclusiveLock on public.smoke_items in the lock list.");
                    await Task.Delay(200);
                }
            }
            finally
            {
                // The run holds the lock until it ends; cancelling it rolls the transaction back.
                await CancelRunAsync(session, executionId);
            }

            var finished = await hub.WaitForFinishedAsync(executionId, CancelTimeout);
            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
        }

        [Fact]
        public async Task Table_sizes_lists_the_sample_table_largest_first()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();

            var response = await session.Client.GetAsync($"/api/serverActivity/tableSizes/{connectionId}?database={AppFixture.Database}").ShouldBeAsync(HttpStatusCode.OK);

            var body = await response.JsonAsync();
            Assert.Equal(AppFixture.Database, body.GetProperty("databaseName").GetString());
            var tables = body.GetProperty("tables").EnumerateArray().ToArray();
            var item = Assert.Single(tables, t => t.GetProperty("schema").GetString() == "public" && t.GetProperty("name").GetString() == "smoke_items");
            Assert.True(item.GetProperty("totalBytes").GetInt64() > 0);
            var totals = tables.Select(t => t.GetProperty("totalBytes").GetInt64()).ToArray();
            Assert.Equal(totals.OrderByDescending(x => x), totals);
        }

        [Fact]
        public async Task Table_sizes_does_not_wait_for_a_table_another_session_locks()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();
            var executionId = Guid.NewGuid().ToString();
            await session.PostExecuteAsync(connectionId, "begin; lock table smoke_items in access exclusive mode; select pg_sleep(30);", executionId)
                .ShouldBeAsync(HttpStatusCode.Accepted);
            await hub.WaitForStatementStartedAsync(executionId, Timeout);

            try
            {
                // The lock is taken a moment after StatementStarted: wait until the lock list shows it.
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
                while (true)
                {
                    var locks = (await (await session.Client.GetAsync($"/api/serverActivity/locks/{connectionId}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync())
                        .GetProperty("locks");
                    if (locks.EnumerateArray().Any(l => l.GetProperty("mode").GetString() == "AccessExclusiveLock" && l.GetProperty("granted").GetBoolean()
                        && l.GetProperty("relation").GetString() == "public.smoke_items"))
                    {
                        break;
                    }

                    Assert.True(DateTime.UtcNow < deadline, "The lock on public.smoke_items never showed.");
                    await Task.Delay(200);
                }

                var started = DateTime.UtcNow;
                var response = await session.Client.GetAsync($"/api/serverActivity/tableSizes/{connectionId}?database={AppFixture.Database}").ShouldBeAsync(HttpStatusCode.OK);
                var took = DateTime.UtcNow - started;

                // Well under the 30 seconds the lock lasts (and under the 3 second lock timeout).
                Assert.True(took < TimeSpan.FromSeconds(3), $"Table sizes took {took.TotalSeconds:0.0} seconds.");
                var body = await response.JsonAsync();
                Assert.DoesNotContain(body.GetProperty("tables").EnumerateArray(),
                    t => t.GetProperty("schema").GetString() == "public" && t.GetProperty("name").GetString() == "smoke_items");
                Assert.True(body.GetProperty("lockedTables").GetInt32() >= 1);
            }
            finally
            {
                await CancelRunAsync(session, executionId);
            }

            var finished = await hub.WaitForFinishedAsync(executionId, CancelTimeout);
            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
        }

        [Fact]
        public async Task An_unknown_connection_is_refused_by_every_endpoint()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var unknown = Guid.NewGuid().ToString();

            await session.Client.GetAsync($"/api/serverActivity/sessions/{unknown}").ShouldBeAsync(HttpStatusCode.BadRequest);
            await session.Client.GetAsync($"/api/serverActivity/locks/{unknown}").ShouldBeAsync(HttpStatusCode.BadRequest);
            await session.Client.GetAsync($"/api/serverActivity/tableSizes/{unknown}?database={AppFixture.Database}").ShouldBeAsync(HttpStatusCode.BadRequest);
            await PostAsync(session, "cancel", unknown, 1).ShouldBeAsync(HttpStatusCode.BadRequest);
            await PostAsync(session, "terminate", unknown, 1).ShouldBeAsync(HttpStatusCode.BadRequest);
        }
    }

    // The public demo's guests share one database role, so the activity view is off for them.
    [Collection(DemoCollection.Name)]
    public class ServerActivityGuestTests
    {
        private readonly DemoAppFixture _fixture;

        public ServerActivityGuestTests(DemoAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_guest_is_refused_by_every_endpoint()
        {
            using var guest = await _fixture.NewGuestAsync();
            var id = Guid.NewGuid().ToString();

            var response = await guest.Client.GetAsync($"/api/serverActivity/sessions/{id}").ShouldBeAsync(HttpStatusCode.Forbidden);
            Assert.Equal("Not available in the demo.", await response.ErrorMessageAsync());
            await guest.Client.GetAsync($"/api/serverActivity/locks/{id}").ShouldBeAsync(HttpStatusCode.Forbidden);
            await guest.Client.GetAsync($"/api/serverActivity/tableSizes/{id}?database=postgres").ShouldBeAsync(HttpStatusCode.Forbidden);
            await guest.Client.PostAsJsonAsync($"/api/serverActivity/cancel/{id}", new { pid = 1 }).ShouldBeAsync(HttpStatusCode.Forbidden);
            await guest.Client.PostAsJsonAsync($"/api/serverActivity/terminate/{id}", new { pid = 1 }).ShouldBeAsync(HttpStatusCode.Forbidden);
        }
    }
}
