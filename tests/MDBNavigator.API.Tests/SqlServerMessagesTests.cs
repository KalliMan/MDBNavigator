using MDBNavigator.API.Tests.Infrastructure;
using System.Diagnostics;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // StatementFinished and Notice for MS SQL Server batches; mirrors MessagesTests. Each fact signs in a fresh user,
    // connects, and listens on the hub first.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerMessagesTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerMessagesTests(SqlServerAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task Each_batch_that_ran_reports_its_rows_and_time()
        {
            var run = await RunAsync("select 1\nGO\nselect 2 union all select 3");

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var results = run.StatementResults!;
            Assert.Equal([0, 1], results.Select(result => result.GetProperty("statementIndex").GetInt32()));
            Assert.Equal([1L, 2L], results.Select(result => result.GetProperty("rowCount").GetInt64()));
            Assert.All(results, result => Assert.Equal(1, result.GetProperty("resultSetCount").GetInt32()));
            Assert.All(results, result => Assert.True(result.GetProperty("elapsedMs").GetInt64() >= 0));
            Assert.Equal(
                run.Statements.Select(started => started.GetProperty("line").GetInt32()),
                results.Select(result => result.GetProperty("line").GetInt32()));
            Assert.Equal([0, "select 1\nGO\n".Length], results.Select(result => result.GetProperty("offset").GetInt32()));
            Assert.Equal("CommandFinished", run.Arrival![^1]);
        }

        [Fact]
        public async Task A_batch_counts_its_result_sets_and_adds_up_their_rows()
        {
            var run = await RunAsync("select 1 union all select 2; select 3; select 4 where 1 = 0");

            var result = Assert.Single(run.StatementResults!);
            Assert.Equal(3, result.GetProperty("resultSetCount").GetInt32());
            Assert.Equal(3, result.GetProperty("rowCount").GetInt64());
        }

        [Fact]
        public async Task A_batch_that_changes_rows_reports_how_many_in_all()
        {
            var run = await RunAsync(
                "create table #messages_t (id int); insert into #messages_t values (1), (2); update #messages_t set id = 3 where id = 1;\nGO\ndelete from #messages_t");

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var results = run.StatementResults!;
            Assert.Equal([3, 2], results.Select(result => result.GetProperty("recordsAffected").GetInt32()));
            Assert.All(results, result => Assert.Equal(0, result.GetProperty("resultSetCount").GetInt32()));
            Assert.Equal(5, run.Finished.GetProperty("recordsAffected").GetInt32());
        }

        [Fact]
        public async Task A_batch_with_nocount_reports_no_count()
        {
            var run = await RunAsync("set nocount on; create table #messages_n (id int); insert into #messages_n values (1);");

            Assert.Equal(-1, Assert.Single(run.StatementResults!).GetProperty("recordsAffected").GetInt32());
        }

        [Fact]
        public async Task A_select_without_rows_still_has_a_result_set()
        {
            var run = await RunAsync("select 1 as a where 1 = 0");

            var result = Assert.Single(run.StatementResults!);
            Assert.Equal(0, result.GetProperty("rowCount").GetInt64());
            Assert.Equal(1, result.GetProperty("resultSetCount").GetInt32());
        }

        [Fact]
        public async Task A_select_has_no_records_affected()
        {
            var run = await RunAsync("select 1");

            Assert.Equal(-1, Assert.Single(run.StatementResults!).GetProperty("recordsAffected").GetInt32());
        }

        [Fact]
        public async Task A_failure_in_a_later_batch_keeps_the_lines_of_the_earlier_ones()
        {
            var run = await RunAsync("select 1\nGO\nselect * from no_such_table_for_messages");

            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.Equal(0, Assert.Single(run.StatementResults!).GetProperty("statementIndex").GetInt32());
        }

        [Fact]
        public async Task A_print_does_not_disturb_the_run()
        {
            var run = await RunAsync("print 'hello'; select 1 as a");

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            Assert.Equal(1, Assert.Single(run.StatementResults!).GetProperty("rowCount").GetInt64());
        }

        [Fact]
        public async Task What_the_server_says_while_a_batch_runs_arrives_as_notices()
        {
            var run = await RunAsync("print 'hello'; raiserror('careful', 10, 1); select 1 as a");

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var notices = run.Notices!;
            Assert.Equal(["INFO", "INFO"], notices.Select(notice => notice.GetProperty("severity").GetString()));
            Assert.Equal(["hello", "careful"], notices.Select(notice => notice.GetProperty("message").GetString()));
            Assert.All(notices, notice => Assert.Equal(0, notice.GetProperty("statementIndex").GetInt32()));
            Assert.All(notices, notice => Assert.Equal(System.Text.Json.JsonValueKind.Null, notice.GetProperty("detail").ValueKind));
            Assert.All(notices, notice => Assert.Equal(System.Text.Json.JsonValueKind.Null, notice.GetProperty("hint").ValueKind));
            Assert.Single(run.StatementResults!);
        }

        [Fact]
        public async Task A_warning_arrives_as_a_notice()
        {
            var run = await RunAsync("select max(note) as m from dbo.smoke_items");

            var notice = Assert.Single(run.Notices!);
            Assert.Equal("INFO", notice.GetProperty("severity").GetString());
            Assert.Equal("Warning: Null value is eliminated by an aggregate or other SET operation.", notice.GetProperty("message").GetString());
        }

        [Fact]
        public async Task A_notice_carries_the_batch_it_came_from()
        {
            var run = await RunAsync("select 1\nGO\nprint 'second'");

            Assert.Equal(1, Assert.Single(run.Notices!).GetProperty("statementIndex").GetInt32());
        }

        [Fact]
        public async Task A_notice_before_a_failure_still_arrives_before_the_end_of_the_run()
        {
            var run = await RunAsync("print 'before'; select * from no_such_table_for_messages");

            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.Equal("before", Assert.Single(run.Notices!).GetProperty("message").GetString());
            Assert.Empty(run.StatementResults!);
            var arrival = run.Arrival!.ToList();
            Assert.True(arrival.IndexOf("Notice") < arrival.IndexOf("CommandFinished"));
            Assert.Equal("CommandFinished", arrival[^1]);
        }

        // SQL Server holds PRINT output back until the batch ends or its buffer fills; RAISERROR ... WITH NOWAIT is sent at
        // once, so it arrives while the batch still runs. The batch waits two seconds after it, so the notice must arrive
        // at least one second before the batch's StatementFinished: an order alone would also hold for a notice held back
        // to the batch's end, and the second left over is room for the hub's long polling on a slow machine.
        // The hub records no times, so the test polls its queues every 20 ms (the shared HubListener stays as it is).
        [Fact]
        public async Task RAISERROR_WITH_NOWAIT_arrives_while_its_batch_still_runs()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            await SqlServerAppFixture.EnsureListeningAsync(session, connectionId, hub);
            var executionId = Guid.NewGuid().ToString();

            var clock = Stopwatch.StartNew();
            var response = await SqlServerAppFixture.PostExecuteAsync(session, connectionId,
                "raiserror('now', 0, 1) with nowait; waitfor delay '00:00:02'; select 1 as a", executionId);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            TimeSpan? noticeAt = null;
            TimeSpan? statementFinishedAt = null;
            while (statementFinishedAt is null && clock.Elapsed < TimeSpan.FromSeconds(30))
            {
                // StatementFinished first: a notice first seen in the same poll counts as arriving with it, not before.
                if (hub.StatementResults(executionId).Count > 0)
                {
                    statementFinishedAt = clock.Elapsed;
                }
                if (noticeAt is null && hub.Notices(executionId).Count > 0)
                {
                    noticeAt = clock.Elapsed;
                }
                await Task.Delay(20);
            }
            var finished = await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(30));

            Assert.Equal("Completed", finished.GetProperty("status").GetString());
            Assert.Equal("now", Assert.Single(hub.Notices(executionId)).GetProperty("message").GetString());
            Assert.NotNull(noticeAt);
            Assert.NotNull(statementFinishedAt);
            Assert.True(statementFinishedAt.Value - noticeAt.Value >= TimeSpan.FromSeconds(1),
                $"The notice arrived at {noticeAt.Value.TotalMilliseconds:0} ms, StatementFinished at {statementFinishedAt.Value.TotalMilliseconds:0} ms.");
        }

        [Fact]
        public async Task Notices_beyond_the_limit_are_replaced_by_one_note_saying_how_many()
        {
            var run = await RunAsync("set nocount on; declare @i int = 1; while @i <= 1100 begin print concat('n ', @i); set @i += 1; end");

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var notices = run.Notices!;
            Assert.Equal(1001, notices.Count);
            Assert.Equal("n 1", notices[0].GetProperty("message").GetString());
            Assert.Equal("n 1000", notices[999].GetProperty("message").GetString());
            Assert.Equal("INFO", notices[^1].GetProperty("severity").GetString());
            Assert.Equal("100 more notices were not shown.", notices[^1].GetProperty("message").GetString());
        }

        private async Task<QueryRun> RunAsync(string sql)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            return await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub);
        }
    }
}
