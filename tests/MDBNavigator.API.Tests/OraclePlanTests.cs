using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Oracle;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The plan option of a run on Oracle (plan 2.21h): EXPLAIN PLAN (Estimate), and the query itself with Oracle's statistics per step
    // (Analyze). Written once, run against Oracle Free and XE. The runner has the rights of an ordinary user; SYSTEM may also read the
    // two views that Analyze needs. Both work in the runner's schema.
    public abstract class OraclePlanTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        private readonly OracleServerFixture _fixture;

        protected OraclePlanTests(OracleServerFixture fixture) => _fixture = fixture;

        // note_down writes in a transaction of its own, so a call is seen even when everything around it is rolled back.
        private const string Objects = """
            declare
              procedure once(sql_text varchar2) is
              begin
                execute immediate sql_text;
                -- A read-only transaction doesn't read a table in its first second (ORA-01466).
                dbms_session.sleep(2);
              exception when others then if sqlcode <> -955 then raise; end if;
              end;
            begin
              once('create table schema_runner.plan_written (id number)');
              once('create table schema_runner.plan_items (id number primary key, big_id number, title varchar2(50))');
              -- With rows and statistics, or Oracle looks at the table while it plans and has no variants to choose from.
              once('create table schema_runner.plan_many (id primary key, v) as select level, level from dual connect by level <= 20000');
              dbms_stats.gather_table_stats('SCHEMA_RUNNER', 'PLAN_MANY');
            end;
            /
            delete from schema_runner.plan_written;
            commit;
            create or replace function schema_runner.plan_note(a number) return number is
              pragma autonomous_transaction;
            begin
              insert into schema_runner.plan_written values (a); commit; return a;
            end;
            /
            create or replace function schema_runner.plan_lookup(a number) return number is n number;
            begin
              select count(*) into n from schema_runner.run_rows where id = a; return n;
            end;
            /
            """;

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

            public static async Task<Tab> OpenAsync(OracleServerFixture fixture, AppFixture app, string user, string password)
            {
                var (session, _, _) = await app.NewUserAsync();
                var connectionId = await fixture.ConnectAsync(session, fixture.ConnectBody(user, password));
                return new Tab(session, await session.ListenAsync(), connectionId);
            }

            public Task<QueryRun> RunAsync(string sql, string? plan = null) => OracleServerFixture.RunAsync(_session, _connectionId, sql, _hub, plan);

            public async Task<(JsonElement Finished, TimeSpan Took)> StartAndStopAsync(string sql, string plan, TimeSpan after)
            {
                var executionId = Guid.NewGuid().ToString();
                await OracleServerFixture.PostExecuteAsync(_session, _connectionId, sql, executionId, plan).ShouldBeAsync(HttpStatusCode.Accepted);
                await _hub.WaitForStatementStartedAsync(executionId, Timeout);
                await Task.Delay(after);
                var clock = Stopwatch.StartNew();
                await _session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
                return (await _hub.WaitForFinishedAsync(executionId, Timeout), clock.Elapsed);
            }

            public async ValueTask DisposeAsync()
            {
                await _hub.DisposeAsync();
                _session.Dispose();
            }
        }

        private Task<Tab> RunnerAsync(AppFixture? app = null)
            => Tab.OpenAsync(_fixture, app ?? _fixture.App, OracleServerFixture.RunnerUser, OracleServerFixture.UserPassword);

        private Task<Tab> SystemAsync(AppFixture? app = null)
            => Tab.OpenAsync(_fixture, app ?? _fixture.App, OracleServerFixture.SystemUser, OracleServerFixture.Password);

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        private static void AssertCompleted(QueryRun run) => Assert.True(Status(run) == "Completed", Error(run));

        private static JsonElement PlanOf(QueryRun run)
        {
            AssertCompleted(run);
            return JsonDocument.Parse(Assert.Single(Assert.Single(Assert.Single(run.Batches).GetProperty("rows").EnumerateArray()).EnumerateArray()).GetString()!).RootElement;
        }

        private static List<JsonElement> StepsOf(QueryRun run) => PlanOf(run).GetProperty("steps").EnumerateArray().ToList();

        private static string? Text(JsonElement step, string name) => step.TryGetProperty(name, out var value) ? value.GetString() : null;

        private Task<long> WrittenAsync() => _fixture.ScalarAsync("select count(*) from schema_runner.plan_written");

        [Fact]
        public async Task Explain_returns_the_steps_as_one_json_cell_and_runs_nothing()
        {
            await _fixture.RunAsSystemAsync(Objects);
            await using var tab = await RunnerAsync();

            var run = await tab.RunAsync("select * from plan_items where id = 7 and title = 'it''s' and plan_note(big_id) > 1", "Estimate");

            var steps = StepsOf(run);
            var field = Assert.Single(Assert.Single(run.Batches).GetProperty("fields").EnumerateArray());
            Assert.Equal("QUERY PLAN", field.GetProperty("fieldName").GetString());
            Assert.Equal("oracle-json", field.GetProperty("dataTypeName").GetString());
            Assert.Equal("Json", field.GetProperty("category").GetString());
            Assert.Equal(1, Assert.Single(run.Statements).GetProperty("statementCount").GetInt32());
            Assert.Equal(["SELECT STATEMENT", "TABLE ACCESS", "INDEX"], steps.Select(step => Text(step, "operation")));
            Assert.Equal([0, 1, 2], steps.Select(step => step.GetProperty("id").GetInt32()));
            Assert.Equal("PLAN_ITEMS", Text(steps[1], "object"));
            Assert.Contains("'it''s'", Text(steps[1], "filter"), StringComparison.Ordinal);
            Assert.Equal("\"ID\"=7", Text(steps[2], "access"));
            Assert.All(steps, step => Assert.False(step.TryGetProperty("starts", out _)));
            Assert.False(PlanOf(run).TryGetProperty("elapsedMs", out _));
            Assert.Equal(0, await WrittenAsync());
        }

        // An old one, of another form, which a plain EXPLAIN PLAN would take and fail on.
        [Fact]
        public async Task A_plan_table_of_the_schema_is_not_used()
        {
            await _fixture.RunAsSystemAsync("create table schema_runner.plan_table (statement_id varchar2(30), remarks varchar2(80));");
            try
            {
                await using var runner = await RunnerAsync();
                await using var system = await SystemAsync();

                Assert.NotEmpty(StepsOf(await runner.RunAsync("select * from run_rows", "Estimate")));
                Assert.NotEmpty(StepsOf(await system.RunAsync("select * from run_rows", "Estimate")));
                Assert.Equal(0, await _fixture.ScalarAsync("select count(*) from schema_runner.plan_table"));
            }
            finally
            {
                await _fixture.RunAsSystemAsync("drop table schema_runner.plan_table purge;");
            }
        }

        [Fact]
        public async Task Explain_of_a_change_changes_nothing()
        {
            await _fixture.RunAsSystemAsync(Objects);
            await using var tab = await RunnerAsync();

            foreach (var (sql, operation) in new[]
            {
                ("insert into plan_written select id from run_big", "INSERT STATEMENT"),
                ("update run_big set s = 'y' where id = 1", "UPDATE STATEMENT"),
                ("delete from run_big", "DELETE STATEMENT"),
                ("merge into plan_written w using run_big b on (w.id = b.id) when not matched then insert values (b.id)", "MERGE STATEMENT"),
                ("create table plan_made as select * from run_big", "CREATE TABLE STATEMENT"),
                ("create index plan_ix on run_big (s)", "CREATE INDEX STATEMENT"),
            })
            {
                Assert.Equal(operation, Text(StepsOf(await tab.RunAsync(sql, "Estimate"))[0], "operation"));
            }

            Assert.Equal(0, await WrittenAsync());
            Assert.Equal(100000, await _fixture.ScalarAsync("select count(*) from schema_runner.run_big where s <> 'y'"));
            Assert.Equal(0, await _fixture.ScalarAsync("select count(*) from all_objects where owner = 'SCHEMA_RUNNER' and object_name in ('PLAN_MADE', 'PLAN_IX')"));
            // The tab's next run is an ordinary one.
            AssertCompleted(await tab.RunAsync("insert into plan_written values (1)"));
            Assert.Equal(1, await WrittenAsync());
        }

        [Fact]
        public async Task Analyze_returns_what_really_happened_and_none_of_the_rows()
        {
            await using var tab = await SystemAsync();

            var run = await tab.RunAsync("select id from run_big where id <= 10", "Analyze");

            Assert.Equal(0, run.Finished.GetProperty("rowCount").GetInt64());
            Assert.True(PlanOf(run).GetProperty("elapsedMs").GetDouble() > 0);
            var steps = StepsOf(run);
            Assert.All(steps, step => Assert.Equal(1, step.GetProperty("starts").GetDouble()));
            Assert.All(steps, step => Assert.Equal(10, step.GetProperty("actualRows").GetDouble()));
            Assert.Equal("RUN_BIG", Text(steps[1], "object"));
            Assert.True(steps[1].GetProperty("buffers").GetDouble() > 100);

            // Once more: the numbers are those of one run.
            Assert.Equal(1, StepsOf(await tab.RunAsync("select id from run_big where id <= 10", "Analyze"))[1].GetProperty("starts").GetDouble());
        }

        // Each of these makes the server or the driver run something else during the query. Its plan must still be the one that is found.
        [Theory]
        [InlineData("select plan_lookup(id) from run_big where id <= 20", "RUN_BIG", 20)]
        [InlineData("select p from run_points", "RUN_POINTS", 1)]
        [InlineData("select id, plan_lookup(id) from (select id from run_big order by id) where rownum <= 5", "RUN_BIG", null)]
        [InlineData("select cursor(select * from run_rows r where r.id = b.id) c from run_big b where id <= 1000", "RUN_BIG", 1000)]
        [InlineData("select c, b, l from run_values", "RUN_VALUES", null)]
        public async Task Analyze_finds_the_plan_of_the_query_itself(string sql, string table, int? rows)
        {
            await _fixture.RunAsSystemAsync(Objects);
            await using var tab = await SystemAsync();

            var steps = StepsOf(await tab.RunAsync(sql, "Analyze"));

            Assert.Equal("SELECT STATEMENT", Text(steps[0], "operation"));
            var scan = Assert.Single(steps, step => Text(step, "object") == table);
            Assert.True(rows is null || rows == scan.GetProperty("actualRows").GetDouble());
        }

        // The statistics of a hash join's and a nested loop's variant are both in the server's table.
        [Fact]
        public async Task An_adaptive_plan_has_only_the_steps_in_use()
        {
            await _fixture.RunAsSystemAsync(Objects);
            await using var tab = await SystemAsync();
            const string sql = "select * from run_big b join plan_many i on i.id = b.id where b.s = 'z' and b.id < 3";

            foreach (var plan in new[] { "Estimate", "Analyze" })
            {
                var run = await tab.RunAsync(sql, plan);
                var steps = StepsOf(run);

                // Or the rest would prove nothing.
                Assert.Equal("yes", PlanOf(run).GetProperty("notes").GetProperty("adaptive_plan").GetString());
                Assert.Equal(Enumerable.Range(0, steps.Count), steps.Select(step => step.GetProperty("id").GetInt32()));
                Assert.All(steps.Skip(1), step => Assert.InRange(step.GetProperty("parent").GetInt32(), 0, step.GetProperty("id").GetInt32() - 1));
                Assert.DoesNotContain(steps, step => Text(step, "operation") == "STATISTICS COLLECTOR");
            }
        }

        [Fact]
        public async Task Analyze_without_the_right_names_it_and_doesn_t_run_the_query()
        {
            await _fixture.RunAsSystemAsync(Objects);
            await using var tab = await RunnerAsync();

            var run = await tab.RunAsync("select plan_note(id) from run_big where id < 3", "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.Equal(OracleExplain.NoRightToAnalyzeMessage, Error(run));
            Assert.Equal(0, await WrittenAsync());
        }

        [Fact]
        public async Task Analyze_refuses_for_update_and_says_why()
        {
            await using var tab = await SystemAsync();
            const string sql = "select * from run_rows for update";

            AssertCompleted(await tab.RunAsync(sql, "Estimate"));
            var run = await tab.RunAsync(sql, "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("ORA-01456:", Error(run), StringComparison.Ordinal);
            Assert.Contains(OracleExplain.ReadOnlyHint, Error(run), StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_view_on_tables_that_the_user_may_not_read_is_refused_with_a_hint()
        {
            await using var tab = await RunnerAsync();

            var run = await tab.RunAsync("select count(*) from all_tables", "Estimate");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("ORA-01039:", Error(run), StringComparison.Ordinal);
            Assert.Contains(OracleExplain.UnderlyingHint, Error(run), StringComparison.Ordinal);
        }

        [Fact]
        public async Task A_create_that_has_no_plan_is_refused_with_a_hint()
        {
            await using var tab = await RunnerAsync();

            var run = await tab.RunAsync("create view plan_view as select 1 a from dual", "Estimate");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("ORA-00900:", Error(run), StringComparison.Ordinal);
            Assert.Contains(OracleExplain.NotExplainedHint, Error(run), StringComparison.Ordinal);
            // Nothing to mark: the server's place is behind the statement's end.
            Assert.False(run.Finished.TryGetProperty("errorOffset", out var offset) && offset.ValueKind == JsonValueKind.Number);
        }

        [Theory]
        [InlineData("Analyze", "insert into plan_written values (1)", OracleExplain.NotForAnalyzeMessage)]
        [InlineData("Estimate", "select 1 from dual; select 2 from dual", OracleExplain.SeveralStatementsMessage)]
        [InlineData("Estimate", "begin null; end;", OracleExplain.NotExplainableMessage)]
        [InlineData("Estimate", "-- only a comment", OracleExplain.NoStatementMessage)]
        public async Task What_can_t_be_explained_is_refused_before_anything_is_sent(string plan, string sql, string message)
        {
            await using var tab = await SystemAsync();

            var run = await tab.RunAsync(sql, plan);

            Assert.Equal("Failed", Status(run));
            Assert.Equal(message, Error(run));
            Assert.Empty(run.Statements);
        }

        [Theory]
        [InlineData("Estimate")]
        [InlineData("Analyze")]
        public async Task An_error_points_into_the_editor(string plan)
        {
            await using var tab = await SystemAsync();
            const string sql = "-- ö\nselect 'ö', nosuch from run_rows;";

            var run = await tab.RunAsync(sql, plan);

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("ORA-00904:", Error(run), StringComparison.Ordinal);
            Assert.Equal(sql.IndexOf("nosuch", StringComparison.Ordinal), run.Finished.GetProperty("errorOffset").GetInt32());
        }

        private const string Slow = "select count(*) from run_big a, run_big b where a.id + b.id = 0";

        [Fact]
        public async Task Stop_ends_a_slow_Analyze()
        {
            await using var tab = await SystemAsync();

            var (finished, took) = await tab.StartAndStopAsync(Slow, "Analyze", TimeSpan.FromSeconds(1));

            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            Assert.True(took < TimeSpan.FromSeconds(5), $"Stop took {took}.");
        }

        [Fact]
        public async Task The_limits_of_the_server_count_for_a_plan_too()
        {
            await using var tab = await SystemAsync(_fixture.Limits);

            var slow = await tab.RunAsync(Slow, "Analyze");
            var large = await tab.RunAsync(string.Join(" union all ", Enumerable.Range(1, 400).Select(id => $"select id from run_big where id = {id}")), "Estimate");

            Assert.Equal("Failed", Status(slow));
            Assert.Equal("Stopped after 3 seconds, this server's time limit for one run.", Error(slow));
            Assert.Equal("Failed", Status(large));
            Assert.Matches(@"^The plan is .+, more than this server's limit of .+ per row \(QueryExecution:MaxRowBytes\)\.$", Error(large));
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OraclePlanTestsOnFree : OraclePlanTests
    {
        public OraclePlanTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OraclePlanTestsOnXe : OraclePlanTests
    {
        public OraclePlanTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
