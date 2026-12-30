using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Copy Tables within one server type, against the test container's PostgreSQL. What one table's copy does is in TableCopyTests;
    // here it is what a batch adds: the order, the outcome of each table, Stop, and the limits. Each fact has its own two schemas.
    [Collection(ApiCollection.Name)]
    public class TableCopyBatchTests
    {
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

        // Long enough to be stopped, as in TableCopyTests.
        private const string BigTable = "create table @S.b_big as select g as id, repeat('x', 100) as v from generate_series(1, 2000000) g;";

        private readonly AppFixture _fixture;

        public TableCopyBatchTests(AppFixture fixture) => _fixture = fixture;

        // ---- Helpers ----

        private sealed record Env(ApiSession Session, string ConnectionId, HubListener Hub, string Source, string Target) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                await Hub.DisposeAsync();
                Session.Dispose();
            }

            // @S and @T in the text are the two schemas.
            public async Task RunAsync(string sql)
            {
                var run = await Session.RunAsync(ConnectionId, sql.Replace("@S", Source).Replace("@T", Target), Hub);
                Assert.True(run.Finished.GetProperty("status").GetString() == "Completed", $"Setup failed: {run.Finished.GetProperty("error")}");
            }

            public Dictionary<string, object?> Body(params string[] tables) => new()
            {
                ["copyId"] = Guid.NewGuid().ToString(),
                ["sourceConnectionId"] = ConnectionId, ["sourceDatabase"] = AppFixture.Database, ["sourceSchema"] = Source,
                ["targetConnectionId"] = ConnectionId, ["targetDatabase"] = AppFixture.Database, ["targetSchema"] = Target,
                ["tables"] = tables
            };

            public async Task<string> StartAsync(Dictionary<string, object?> body)
            {
                var answer = await (await Session.Client.PostAsJsonAsync("/api/tableCopy/batch", body).ShouldBeAsync(HttpStatusCode.Accepted)).JsonAsync();
                Assert.Equal((string?)body["copyId"], Text(answer, "id"));
                return (string)body["copyId"]!;
            }

            public async Task<(string CopyId, JsonElement Finished)> CopyAsync(Dictionary<string, object?> body)
            {
                var copyId = await StartAsync(body);
                return (copyId, await Hub.WaitForCopyBatchFinishedAsync(copyId, CopyTimeout));
            }

            public Task<HttpResponseMessage> RowsAsync(string schema, string table, string database = AppFixture.Database)
                => Session.Client.PostAsJsonAsync($"/api/tableData/rows/{ConnectionId}", new { database, schema, table });

            // One string per row.
            public async Task<string[]> RowsTextAsync(string schema, string table, string database = AppFixture.Database)
                => [.. (await (await RowsAsync(schema, table, database).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync()).GetProperty("rows").EnumerateArray()
                    .Select(row => string.Join("|", row.GetProperty("values").EnumerateArray().Select(value => value.GetString() ?? "<null>")))];

            public Task CancelAsync(string copyId)
                => Session.Client.PostAsync($"/api/tableCopy/cancel/{copyId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
        }

        private async Task<Env> NewEnvAsync(string? setup = null)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            var name = Guid.NewGuid().ToString("N");
            var env = new Env(session, await session.ConnectAsync(), await session.ListenAsync(), $"from_{name}", $"to_{name}");
            await env.RunAsync($"create schema @S; create schema @T; {setup}");
            return env;
        }

        private const string ThreeTables = """
            create table @S.a (id int primary key, v text); insert into @S.a values (1, 'x'), (2, null);
            create table @S.b (id int primary key, n numeric(10,2)); insert into @S.b values (1, 1.50);
            create table @S.c (id int primary key);
            """;

        private static string? Text(JsonElement element, string property) => element.GetProperty(property).GetString();

        // "a: Completed", in the message's order.
        private static string[] Results(JsonElement finished)
            => [.. finished.GetProperty("tables").EnumerateArray().Select(table => $"{Text(table, "table")}: {Text(table, "status")}")];

        private static JsonElement Result(JsonElement finished, int index) => finished.GetProperty("tables")[index];

        // ---- The tables ----

        // Why the dialog can leave the partitions out of its list.
        [Fact]
        public async Task A_partitioned_table_brings_the_rows_of_its_partitions()
        {
            await using var env = await NewEnvAsync("""
                create table @S.p (id int, made date) partition by range (made);
                create table @S.p_a partition of @S.p for values from ('2020-01-01') to ('2021-01-01');
                create table @S.p_b partition of @S.p for values from ('2021-01-01') to ('2022-01-01');
                insert into @S.p values (1, '2020-05-05'), (2, '2021-05-05');
                """);

            var (_, finished) = await env.CopyAsync(env.Body("p"));

            Assert.Equal(["p: Completed"], Results(finished));
            Assert.Equal(2, Result(finished, 0).GetProperty("rowsCopied").GetInt64());
        }

        [Fact]
        public async Task Several_tables_are_copied_into_another_database_in_the_order_of_the_request()
        {
            await using var env = await NewEnvAsync(ThreeTables);
            var database = $"batch_{Guid.NewGuid():N}";
            await env.RunAsync($"create database {database}");
            var body = env.Body("b", "a", "c");
            body["targetDatabase"] = database;
            body["targetSchema"] = "public";

            var (copyId, finished) = await env.CopyAsync(body);

            Assert.Equal("Completed", Text(finished, "status"));
            Assert.Equal(["b: Completed", "a: Completed", "c: Completed"], Results(finished));
            Assert.Equal([1L, 2L, 0L], finished.GetProperty("tables").EnumerateArray().Select(table => table.GetProperty("rowsCopied").GetInt64()));
            foreach (var table in new[] { "a", "b", "c" })
            {
                Assert.Equal(await env.RowsTextAsync(env.Source, table), await env.RowsTextAsync("public", table, database));
            }

            // Each table on its own message too, with its place; the whole result last, once, and nothing of a single copy's.
            Assert.Equal([0, 1, 2], env.Hub.CopyBatchTables(copyId).Select(message => message.GetProperty("index").GetInt32()));
            Assert.Equal(["b", "a", "c"], env.Hub.CopyBatchTables(copyId).Select(message => Text(message.GetProperty("table"), "table")));
            var arrival = env.Hub.CopyArrival(copyId);
            Assert.Equal("TableCopyBatchProgress", arrival[0]);
            Assert.Equal("TableCopyBatchFinished", arrival[^1]);
            Assert.Single(arrival, "TableCopyBatchFinished");
            Assert.All(arrival, name => Assert.StartsWith("TableCopyBatch", name));
        }

        [Fact]
        public async Task A_table_that_fails_does_not_end_the_batch()
        {
            await using var env = await NewEnvAsync(ThreeTables + "create table @T.b (other int);");

            var (_, finished) = await env.CopyAsync(env.Body("a", "b", "c"));

            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal(["a: Completed", "b: Failed", "c: Completed"], Results(finished));
            Assert.Contains("already exists", Text(Result(finished, 1), "error"));
            Assert.Null(Text(Result(finished, 1), "errorCode"));
            Assert.Equal(["1|x", "2|<null>"], await env.RowsTextAsync(env.Target, "a"));
            Assert.Empty(await env.RowsTextAsync(env.Target, "c"));
        }

        [Fact]
        public async Task A_missing_source_table_fails_alone()
        {
            await using var env = await NewEnvAsync(ThreeTables);

            var (_, finished) = await env.CopyAsync(env.Body("missing", "a"));

            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal(["missing: Failed", "a: Completed"], Results(finished));
            Assert.Contains("was not found", Text(Result(finished, 0), "error"));
        }

        [Fact]
        public async Task A_database_that_cannot_be_opened_ends_the_batch()
        {
            await using var env = await NewEnvAsync(ThreeTables);
            var body = env.Body("a", "b", "c");
            body["targetConnectionId"] = Guid.NewGuid().ToString();

            var (copyId, finished) = await env.CopyAsync(body);

            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal(["a: Failed", "b: NotStarted", "c: NotStarted"], Results(finished));
            Assert.Equal("NotConnected", Text(Result(finished, 0), "errorCode"));
            Assert.Single(env.Hub.CopyBatchTables(copyId));
        }

        // ---- Stop ----

        [Fact]
        public async Task Stop_ends_the_batch_and_keeps_the_tables_that_are_done()
        {
            await using var env = await NewEnvAsync("create table @S.a (id int); insert into @S.a values (1); create table @S.c (id int);" + BigTable);
            var copyId = await env.StartAsync(env.Body("a", "b_big", "c"));
            Assert.NotNull(await env.Hub.WaitForCopyBatchProgressAsync(copyId,
                progress => progress.GetProperty("index").GetInt32() == 1 && progress.GetProperty("rowsCopied").GetInt64() > 0, CopyTimeout));

            await env.CancelAsync(copyId);

            var finished = await env.Hub.WaitForCopyBatchFinishedAsync(copyId, StopTimeout);
            Assert.Equal("Cancelled", Text(finished, "status"));
            Assert.Equal(["a: Completed", "b_big: Cancelled", "c: NotStarted"], Results(finished));
            Assert.Equal(["1"], await env.RowsTextAsync(env.Target, "a"));
            await env.RowsAsync(env.Target, "b_big").ShouldBeAsync(HttpStatusCode.NotFound);
            await env.RowsAsync(env.Target, "c").ShouldBeAsync(HttpStatusCode.NotFound);
        }

        // ---- The requests ----

        [Fact]
        public async Task A_batch_counts_as_one_running_query()
        {
            await using var env = await NewEnvAsync("create table @S.a (id int);" + BigTable);
            var batch = await env.StartAsync(env.Body("b_big", "a"));

            // Two more are the limit of three. One of them runs and one waits for a worker, which counts too.
            var copies = new List<string>();
            async Task<HttpResponseMessage> CopyBigAsync(string target)
            {
                copies.Add(Guid.NewGuid().ToString());
                return await env.Session.Client.PostAsJsonAsync("/api/tableCopy", new
                {
                    copyId = copies[^1],
                    sourceConnectionId = env.ConnectionId, sourceDatabase = AppFixture.Database, sourceSchema = env.Source, sourceTable = "b_big",
                    targetConnectionId = env.ConnectionId, targetDatabase = AppFixture.Database, targetSchema = env.Target, targetTable = target,
                    mode = "Create"
                });
            }
            await CopyBigAsync("big2").ShouldBeAsync(HttpStatusCode.Accepted);
            await CopyBigAsync("big3").ShouldBeAsync(HttpStatusCode.Accepted);

            var refused = await env.Session.Client.PostAsJsonAsync("/api/tableCopy/batch", env.Body("a")).ShouldBeAsync(HttpStatusCode.TooManyRequests);
            Assert.Contains("You already have 3 queries or copies running.", await refused.ErrorMessageAsync());

            foreach (var id in copies.Append(batch))
            {
                await env.CancelAsync(id);
            }
            await env.Hub.WaitForCopyBatchFinishedAsync(batch, StopTimeout);
            foreach (var id in copies)
            {
                await env.Hub.WaitForCopyFinishedAsync(id, StopTimeout);
            }
        }

        [Fact]
        public async Task A_bad_request_is_refused_before_anything_starts()
        {
            await using var env = await NewEnvAsync();
            async Task<string> RefusedAsync(Dictionary<string, object?> body)
                => await (await env.Session.Client.PostAsJsonAsync("/api/tableCopy/batch", body).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync();

            Assert.Contains("Pick at least one table.", await RefusedAsync(env.Body()));
            Assert.Contains("At most 200 tables can be copied at once.", await RefusedAsync(env.Body([.. Enumerable.Range(0, 201).Select(i => $"t{i}")])));
            Assert.Contains("A table is in the list twice.", await RefusedAsync(env.Body("a", "b", "a")));
            Assert.Contains("A table's name is missing.", await RefusedAsync(env.Body("a", " ")));

            var same = env.Body("a");
            same["targetSchema"] = env.Source;
            Assert.Contains("The tables keep their names, so they need another database or schema.", await RefusedAsync(same));

            // Refused when the body is read, before the validator, so the answer is ASP.NET Core's own.
            var none = env.Body();
            none.Remove("tables");
            var missing = await env.Session.Client.PostAsJsonAsync("/api/tableCopy/batch", none).ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("tables", await missing.Content.ReadAsStringAsync());

            // 200 are fine, and two names that differ only in case are two tables here.
            await env.StartAsync(env.Body([.. Enumerable.Range(0, 198).Select(i => $"t{i}"), "Film", "film"]));
        }

        [Fact]
        public async Task The_same_request_twice_copies_once()
        {
            await using var env = await NewEnvAsync(ThreeTables);
            var body = env.Body("a", "b");
            var copyId = (string)body["copyId"]!;
            var key = Guid.NewGuid().ToString();

            for (var i = 0; i < 2; i++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/tableCopy/batch") { Content = JsonContent.Create(body) };
                request.Headers.Add("Idempotency-Key", key);
                Assert.Equal(copyId, Text(await (await env.Session.Client.SendAsync(request).ShouldBeAsync(HttpStatusCode.Accepted)).JsonAsync(), "id"));
                Assert.Equal("Completed", Text(await env.Hub.WaitForCopyBatchFinishedAsync(copyId, CopyTimeout), "status"));
            }

            // A second batch would begin only after its answer.
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.Single(env.Hub.CopyArrival(copyId), "TableCopyBatchFinished");
        }
    }

    [Collection(DemoCollection.Name)]
    public class TableCopyBatchGuestTests
    {
        private readonly DemoAppFixture _fixture;

        public TableCopyBatchGuestTests(DemoAppFixture fixture) => _fixture = fixture;

        [Theory]
        [InlineData("batch")]
        [InlineData("batch/review")]
        public async Task A_guest_is_refused(string route)
        {
            using var guest = await _fixture.NewGuestAsync();
            var id = Guid.NewGuid().ToString();

            var response = await guest.Client.PostAsJsonAsync($"/api/tableCopy/{route}", new
            {
                copyId = id,
                sourceConnectionId = id, sourceDatabase = "postgres", sourceSchema = "public",
                targetConnectionId = id, targetDatabase = "postgres", targetSchema = "other",
                tables = new[] { "t" }
            }).ShouldBeAsync(HttpStatusCode.Forbidden);

            Assert.Equal("Not available in the demo.", await response.ErrorMessageAsync());
        }
    }
}
