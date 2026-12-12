using MDBNavigator.API.Tests.Infrastructure;

namespace MDBNavigator.API.Tests
{
    // What the Messages panel is fed with: StatementFinished after each statement and Notice for what the server says
    // while it runs. Each fact signs in a fresh user, connects, and listens on the hub before it starts a query.
    [Collection(ApiCollection.Name)]
    public class MessagesTests
    {
        private readonly AppFixture _fixture;

        public MessagesTests(AppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task Each_statement_that_ran_reports_its_rows_and_time()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId, "select 1; select 2 union all select 3;", hub);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var results = run.StatementResults!;
            Assert.Equal(2, results.Count);
            Assert.Equal([0, 1], results.Select(result => result.GetProperty("statementIndex").GetInt32()));
            Assert.Equal([1L, 2L], results.Select(result => result.GetProperty("rowCount").GetInt64()));
            Assert.All(results, result => Assert.Equal(1, result.GetProperty("resultSetCount").GetInt32()));
            Assert.All(results, result => Assert.True(result.GetProperty("elapsedMs").GetInt64() >= 0));
            // The line (and offset) are the ones StatementStarted gave the same statement.
            Assert.Equal(
                run.Statements.Select(started => started.GetProperty("line").GetInt32()),
                results.Select(result => result.GetProperty("line").GetInt32()));
            Assert.Equal(0, results[0].GetProperty("offset").GetInt32());
            Assert.Equal("select 1; ".Length, results[1].GetProperty("offset").GetInt32());
            Assert.Empty(run.Notices!);
            // Both arrive before the end of the run.
            Assert.Equal("CommandFinished", run.Arrival![^1]);
        }

        [Fact]
        public async Task A_statement_that_changes_rows_reports_how_many()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId,
                "create temporary table messages_t (id int); insert into messages_t values (1), (2); update messages_t set id = 3 where id = 1;", hub);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var results = run.StatementResults!;
            Assert.Equal(3, results.Count);
            Assert.Equal(2, results[1].GetProperty("recordsAffected").GetInt32());
            Assert.Equal(1, results[2].GetProperty("recordsAffected").GetInt32());
            Assert.All(results, result => Assert.Equal(0, result.GetProperty("rowCount").GetInt64()));
            // DDL and updates without RETURNING send no result set.
            Assert.All(results, result => Assert.Equal(0, result.GetProperty("resultSetCount").GetInt32()));
        }

        [Fact]
        public async Task A_select_without_rows_still_has_a_result_set()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId, "select 1 where false", hub);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var result = Assert.Single(run.StatementResults!);
            Assert.Equal(0, result.GetProperty("rowCount").GetInt64());
            Assert.Equal(1, result.GetProperty("resultSetCount").GetInt32());
        }

        [Fact]
        public async Task A_select_has_no_records_affected()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId, "select 1", hub);

            Assert.Equal(-1, Assert.Single(run.StatementResults!).GetProperty("recordsAffected").GetInt32());
        }

        [Fact]
        public async Task What_the_server_says_while_a_statement_runs_arrives_as_notices()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId,
                "do $$ begin raise notice 'hello %', 42; raise warning 'careful'; end $$;", hub);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var notices = run.Notices!;
            Assert.Equal(["NOTICE", "WARNING"], notices.Select(notice => notice.GetProperty("severity").GetString()));
            Assert.Equal(["hello 42", "careful"], notices.Select(notice => notice.GetProperty("message").GetString()));
            Assert.All(notices, notice => Assert.Equal(0, notice.GetProperty("statementIndex").GetInt32()));
            Assert.Single(run.StatementResults!);
        }

        [Fact]
        public async Task A_notice_carries_its_detail_and_hint_and_the_statement_it_came_from()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId,
                "select 1; do $$ begin raise notice 'with extras' using detail = 'the detail', hint = 'the hint'; raise notice 'plain'; end $$;", hub);

            var notices = run.Notices!;
            Assert.Equal(2, notices.Count);
            Assert.All(notices, notice => Assert.Equal(1, notice.GetProperty("statementIndex").GetInt32()));
            Assert.Equal("the detail", notices[0].GetProperty("detail").GetString());
            Assert.Equal("the hint", notices[0].GetProperty("hint").GetString());
            // Empty means absent, so the UI never prints an empty "Detail:" line.
            Assert.Equal(System.Text.Json.JsonValueKind.Null, notices[1].GetProperty("detail").ValueKind);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, notices[1].GetProperty("hint").ValueKind);
        }

        [Fact]
        public async Task A_notice_before_a_failure_still_arrives_before_the_end_of_the_run()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId,
                "do $$ begin raise notice 'before'; raise exception 'boom'; end $$;", hub);

            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.Equal("before", Assert.Single(run.Notices!).GetProperty("message").GetString());
            // A failed statement has no line of its own.
            Assert.Empty(run.StatementResults!);
            var arrival = run.Arrival!.ToList();
            Assert.True(arrival.IndexOf("Notice") < arrival.IndexOf("CommandFinished"));
            Assert.Equal("CommandFinished", arrival[^1]);
        }

        [Fact]
        public async Task A_failure_in_a_later_statement_keeps_the_lines_of_the_earlier_ones()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId, "select 1; select * from no_such_table_for_messages;", hub);

            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.Equal(0, Assert.Single(run.StatementResults!).GetProperty("statementIndex").GetInt32());
        }

        [Fact]
        public async Task Notices_beyond_the_limit_are_replaced_by_one_note_saying_how_many()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId,
                "do $$ begin for i in 1..1100 loop raise notice 'n %', i; end loop; end $$;", hub);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var notices = run.Notices!;
            Assert.Equal(1001, notices.Count);
            Assert.Equal("n 1", notices[0].GetProperty("message").GetString());
            Assert.Equal("n 1000", notices[999].GetProperty("message").GetString());
            Assert.Equal("INFO", notices[^1].GetProperty("severity").GetString());
            Assert.Equal("100 more notices were not shown.", notices[^1].GetProperty("message").GetString());
        }

        [Fact]
        public async Task A_plan_run_sends_neither_statement_lines_nor_notices()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId, "select * from smoke_items where id = 1", hub, plan: "Estimate");

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            Assert.Empty(run.StatementResults!);
            Assert.Empty(run.Notices!);
        }
    }
}
