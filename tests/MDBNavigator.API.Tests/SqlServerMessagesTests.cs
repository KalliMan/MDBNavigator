using MDBNavigator.API.Tests.Infrastructure;

namespace MDBNavigator.API.Tests
{
    // StatementFinished for MS SQL Server batches; mirrors the StatementFinished facts of MessagesTests. PRINT and other
    // messages as Notice come with 2.8d. Each fact signs in a fresh user, connects, and listens on the hub first.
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
