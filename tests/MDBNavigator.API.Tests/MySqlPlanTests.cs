using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.MySql;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The plan option of a run on MySQL and MariaDB (plan 2.10h): EXPLAIN FORMAT=JSON (Estimate) and EXPLAIN ANALYZE / ANALYZE
    // FORMAT=JSON (Analyze), read in a transaction that changes no table; mirrors SqlServerPlanTests. Written once, run against both
    // servers. The objects are those of CreateRunDatabaseAsync: "written" is empty unless something wrote to it, and note_down,
    // the view noting and hold are root's. The facts connect as WriterUser in RunDatabase unless they say otherwise.
    public abstract class MySqlPlanTests
    {
        private const string ReadOnlyRefusal = "Error 1792 (25006): Cannot execute statement in a READ ONLY transaction";
        private const string TimeLimitMessage = "Stopped after 3 seconds, this server's time limit for one run.";
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan GiveUpTime = TimeSpan.FromSeconds(10);

        private readonly MySqlServerFixture _fixture;

        protected MySqlPlanTests(MySqlServerFixture fixture) => _fixture = fixture;

        private string Format => _fixture.IsMariaDb ? "mariadb-json" : "mysql-json";

        // One signed-in tab of the main app (or of the Limits app) with its connection and hub.
        private sealed class Tab : IAsyncDisposable
        {
            private readonly ApiSession _session;
            private readonly HubListener _hub;
            private readonly string _connectionId;

            private Tab(ApiSession session, HubListener hub, string connectionId)
            {
                _session = session;
                _hub = hub;
                _connectionId = connectionId;
            }

            public static async Task<Tab> OpenAsync(MySqlServerFixture fixture, AppFixture app, string user, string password)
            {
                var (session, _, _) = await app.NewUserAsync();
                var connectionId = await fixture.ConnectAsync(session, fixture.ConnectBody(user, password, MySqlServerFixture.RunDatabase));
                return new Tab(session, await session.ListenAsync(), connectionId);
            }

            public Task<QueryRun> RunAsync(string sql, string? plan = null)
                => MySqlServerFixture.RunAsync(_session, _connectionId, sql, _hub, MySqlServerFixture.RunDatabase, plan);

            // Starts a plan run, waits until its statement has begun and a moment more, presses Stop; the run's end and how long
            // Stop took.
            public async Task<(JsonElement Finished, TimeSpan Took)> StartAndStopAsync(string sql, string plan, TimeSpan after)
            {
                var executionId = Guid.NewGuid().ToString();
                await MySqlServerFixture.PostExecuteAsync(_session, _connectionId, sql, executionId, MySqlServerFixture.RunDatabase, plan)
                    .ShouldBeAsync(HttpStatusCode.Accepted);
                await _hub.WaitForStatementStartedAsync(executionId, Timeout);
                await Task.Delay(after);
                var clock = Stopwatch.StartNew();
                await _session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
                var finished = await _hub.WaitForFinishedAsync(executionId, Timeout);
                return (finished, clock.Elapsed);
            }

            public async ValueTask DisposeAsync()
            {
                await _hub.DisposeAsync();
                _session.Dispose();
            }
        }

        private Task<Tab> WriterAsync(AppFixture? app = null)
            => Tab.OpenAsync(_fixture, app ?? _fixture.App, MySqlServerFixture.WriterUser, MySqlServerFixture.WriterPassword);

        private Task<Tab> RootAsync() => Tab.OpenAsync(_fixture, _fixture.App, MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword);

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        private static void AssertCompleted(QueryRun run) => Assert.True(Status(run) == "Completed", Error(run));

        private static void AssertRefused(QueryRun run, string message)
        {
            Assert.Equal("Failed", Status(run));
            Assert.Equal(message, Error(run));
            // Refused before anything was sent: no statement began.
            Assert.Empty(run.Statements);
        }

        // The plan's JSON, and its root step: MySQL 9 puts it under query_plan.
        private static JsonElement PlanOf(QueryRun run)
            => JsonDocument.Parse(Assert.Single(Assert.Single(Assert.Single(run.Batches).GetProperty("rows").EnumerateArray()).EnumerateArray()).GetString()!).RootElement;

        private static JsonElement RootStep(JsonElement plan) => plan.TryGetProperty("query_plan", out var step) ? step : plan;

        private Task<long> WrittenAsync() => _fixture.ScalarAsync($"select count(*) from {MySqlServerFixture.RunDatabase}.written");

        [Fact]
        public async Task Explain_returns_the_plan_as_one_json_cell_named_by_its_format()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var run = await tab.RunAsync("select * from big where id < 7", "Estimate");

            AssertCompleted(run);
            var batch = Assert.Single(run.Batches);
            var field = Assert.Single(batch.GetProperty("fields").EnumerateArray());
            Assert.Equal("QUERY PLAN", field.GetProperty("fieldName").GetString());
            Assert.Equal(Format, field.GetProperty("dataTypeName").GetString());
            Assert.Equal("Json", field.GetProperty("category").GetString());
            Assert.Equal(1, Assert.Single(run.Statements).GetProperty("statementCount").GetInt32());
            var plan = PlanOf(run);
            if (_fixture.IsMariaDb)
            {
                Assert.Equal(1, plan.GetProperty("query_block").GetProperty("select_id").GetInt32());
                Assert.DoesNotContain("r_loops", plan.GetRawText(), StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains("big", RootStep(plan).GetProperty("operation").GetString(), StringComparison.Ordinal);
                Assert.DoesNotContain("actual_loops", plan.GetRawText(), StringComparison.Ordinal);
            }
        }

        [Fact]
        public async Task Analyze_returns_what_really_happened_and_none_of_the_rows()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var run = await tab.RunAsync("select count(*) from big where id <= 10", "Analyze");

            AssertCompleted(run);
            Assert.Equal(0, run.Finished.GetProperty("rowCount").GetInt64());
            var plan = PlanOf(run);
            Assert.Contains(_fixture.IsMariaDb ? "\"r_loops\"" : "\"actual_loops\"", plan.GetRawText(), StringComparison.Ordinal);
            if (_fixture.IsMariaDb)
            {
                Assert.True(plan.TryGetProperty("query_optimization", out _));
            }
        }

        // A function the plan's query calls can run while the server only plans (MySQL: in a subquery of constants; MariaDB also
        // with constant arguments). The read-only transaction refuses its write, and the user reads why.
        [Theory]
        [InlineData("Estimate", "select * from big where id = (select max(note_down(id)) from big where id < 3)")]
        [InlineData("Analyze", "select * from big where id = (select max(note_down(id)) from big where id < 3)")]
        [InlineData("Analyze", "select note_down(id) from big where id < 3")]
        public async Task A_query_whose_function_writes_is_refused_by_the_read_only_transaction(string plan, string sql)
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var run = await tab.RunAsync(sql, plan);

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith(ReadOnlyRefusal, Error(run), StringComparison.Ordinal);
            Assert.EndsWith(MySqlErrorDescriber.ReadOnlyPlanHint, Error(run), StringComparison.Ordinal);
            Assert.Equal(0, await WrittenAsync());
        }

        // Both servers refuse to explain a query on a view whose function writes, even without running it. EXPLAIN of a view also
        // needs SHOW VIEW on it, which the writer hasn't: 1345 then, as for a plain EXPLAIN in a script.
        [Theory]
        [InlineData("Estimate")]
        [InlineData("Analyze")]
        public async Task A_view_whose_function_writes_is_refused(string plan)
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var root = await RootAsync();
            await using var writer = await WriterAsync();

            var asRoot = await root.RunAsync("select * from noting", plan);
            var asWriter = await writer.RunAsync("select * from noting", plan);

            Assert.StartsWith(ReadOnlyRefusal, Error(asRoot), StringComparison.Ordinal);
            Assert.EndsWith(MySqlErrorDescriber.ReadOnlyPlanHint, Error(asRoot), StringComparison.Ordinal);
            // MariaDB's text starts with "ANALYZE/".
            Assert.StartsWith("Error 1345 (HY000): ", Error(asWriter), StringComparison.Ordinal);
            Assert.EndsWith("EXPLAIN/SHOW can not be issued; lacking privileges for underlying table", Error(asWriter), StringComparison.Ordinal);
            Assert.Equal(0, await WrittenAsync());
        }

        // A change is explained in an ordinary transaction, which the run's reset rolls back. MySQL has no plan of a single-table
        // UPDATE or DELETE in this format and says so.
        [Fact]
        public async Task Explain_of_a_change_changes_nothing()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            AssertCompleted(await tab.RunAsync("insert into written select id from big", "Estimate"));
            AssertCompleted(await tab.RunAsync("replace into written select id from big where id < 5", "Estimate"));
            AssertCompleted(await tab.RunAsync("update big b join written w on w.id = b.id set b.s = 'y'", "Estimate"));
            var update = await tab.RunAsync("update big set s = 'y' where id = 1", "Estimate");
            var delete = await tab.RunAsync("delete from big where id = 1", "Estimate");
            if (_fixture.IsMariaDb)
            {
                AssertCompleted(update);
                AssertCompleted(delete);
            }
            else
            {
                Assert.Equal("Failed", Status(update));
                Assert.Equal(MySqlExplain.NoIteratorPlanMessage, Error(update));
                Assert.Equal(MySqlExplain.NoIteratorPlanMessage, Error(delete));
            }

            Assert.Equal(0, await WrittenAsync());
            Assert.Equal(1000, await _fixture.ScalarAsync($"select count(*) from {MySqlServerFixture.RunDatabase}.big where s <> 'y'"));
            // The tab's next run is an ordinary one, outside any transaction the plan left.
            AssertCompleted(await tab.RunAsync("insert into written values (1)"));
            Assert.Equal(1, await WrittenAsync());
        }

        [Fact]
        public async Task A_user_without_the_right_to_change_can_t_explain_the_change()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await Tab.OpenAsync(_fixture, _fixture.App, MySqlServerFixture.RoleUser, MySqlServerFixture.RolePassword);

            var run = await tab.RunAsync("insert into big (s) values ('x')", "Estimate");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Error 1142 (42000):", Error(run), StringComparison.Ordinal);
        }

        // FOR UPDATE is explained in an ordinary transaction; Analyze is always read-only, which MariaDB refuses FOR UPDATE in.
        [Fact]
        public async Task For_update_is_explained_and_analyzed_where_the_server_allows_it()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            AssertCompleted(await tab.RunAsync("select * from big where id = 1 for update", "Estimate"));
            var analyzed = await tab.RunAsync("select * from big where id = 1 for update", "Analyze");
            if (_fixture.IsMariaDb)
            {
                Assert.StartsWith(ReadOnlyRefusal, Error(analyzed), StringComparison.Ordinal);
            }
            else
            {
                AssertCompleted(analyzed);
            }
        }

        [Theory]
        [InlineData("Analyze", "insert into written values (1)", MySqlExplain.NotForAnalyzeMessage)]
        [InlineData("Analyze", "delete from written", MySqlExplain.NotForAnalyzeMessage)]
        [InlineData("Analyze", "select * from big into outfile '/tmp/plan-test.txt'", MySqlExplain.WritesFileMessage)]
        [InlineData("Estimate", "select 1; select 2", MySqlExplain.SeveralStatementsMessage)]
        [InlineData("Estimate", "delimiter $$\nselect 1; select 2$$", MySqlExplain.SeveralStatementsMessage)]
        [InlineData("Estimate", "select /*!50000 note_down(1) */", MySqlExplain.ExecutableCommentMessage)]
        [InlineData("Estimate", "explain select 1", MySqlExplain.AlreadyExplainMessage)]
        [InlineData("Estimate", "call slow(1)", MySqlExplain.NotExplainableMessage)]
        [InlineData("Estimate", "-- only a comment", MySqlExplain.NoStatementMessage)]
        public async Task What_can_t_be_explained_is_refused_before_anything_is_sent(string plan, string sql, string message)
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            AssertRefused(await tab.RunAsync(sql, plan), message);
            Assert.Equal(0, await WrittenAsync());
        }

        [Fact]
        public async Task A_syntax_error_points_into_the_editor_and_names_the_editor_s_line()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();
            const string sql = "-- note\nselect * frm big";

            var run = await tab.RunAsync(sql, "Estimate");

            Assert.Equal("Failed", Status(run));
            Assert.EndsWith("near 'frm big' at line 2", Error(run), StringComparison.Ordinal);
            Assert.Equal(sql.IndexOf("frm", StringComparison.Ordinal), run.Finished.GetProperty("errorOffset").GetInt32());
        }

        [Fact]
        public async Task Stop_ends_a_slow_Analyze()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var (finished, took) = await tab.StartAndStopAsync("select count(*) from big a, big b, big c where a.id + b.id + c.id = 0", "Analyze",
                TimeSpan.FromSeconds(1));

            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            Assert.True(took < TimeSpan.FromSeconds(5), $"Stop took {took}.");
            Assert.True(await _fixture.NothingRunsAsync(MySqlServerFixture.WriterUser, TimeSpan.FromSeconds(5)), "The query is still running.");
        }

        // hold is root's: the writer can't stop what runs inside it, so the run gives up, and says that nothing can change.
        [Fact]
        public async Task An_Analyze_the_server_doesn_t_stop_is_given_up_and_changes_nothing()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var (finished, took) = await tab.StartAndStopAsync("select hold(id, 130) from big where id = 1", "Analyze", TimeSpan.FromSeconds(0.5));

            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.Equal("Stopped.\n" + MySqlQueryRunner.GaveUpReadOnly, finished.GetProperty("error").GetString());
            Assert.InRange(took, GiveUpTime, TimeSpan.FromSeconds(13));
            Assert.True(await _fixture.NothingRunsAsync(MySqlServerFixture.WriterUser, TimeSpan.FromSeconds(10)), "The function is still running.");
        }

        [Fact]
        public async Task The_time_limit_ends_a_slow_Analyze()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync(_fixture.Limits);

            var run = await tab.RunAsync("select count(*) from big a, big b, big c where a.id + b.id + c.id = 0", "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.Equal(TimeLimitMessage, Error(run));
        }

        // Refused rather than cut: a cut JSON can't be read.
        [Fact]
        public async Task A_plan_over_the_row_limit_is_refused()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync(_fixture.Limits);
            var sql = string.Join(" union all ", Enumerable.Range(1, 400).Select(id => $"select id from big where id = {id}"));

            var run = await tab.RunAsync(sql, "Estimate");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("The plan is ", Error(run), StringComparison.Ordinal);
            Assert.EndsWith("more than this server's limit of 64 KB per row (QueryExecution:MaxRowBytes).", Error(run), StringComparison.Ordinal);
        }

        // The plan's read-only transaction ends with the run: the tab's next run may write.
        [Fact]
        public async Task The_read_only_transaction_ends_with_the_run()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await RootAsync();

            AssertCompleted(await tab.RunAsync("with recursive n as (select 1 as i union all select i + 1 from n where i < 10) select * from n", "Analyze"));
            AssertCompleted(await tab.RunAsync(_fixture.IsMariaDb ? "values (1, 2), (3, 4)" : "values row(1, 2), row(3, 4)", "Analyze"));
            AssertCompleted(await tab.RunAsync("insert into written values (7)"));

            Assert.Equal(1, await WrittenAsync());
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlPlanTestsOnMySql : MySqlPlanTests
    {
        public MySqlPlanTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlPlanTestsOnMariaDb : MySqlPlanTests
    {
        public MySqlPlanTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
