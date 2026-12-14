using MDBNavigator.API.Tests.Infrastructure;

namespace MDBNavigator.API.Tests
{
    // Result sets are numbered per run, and each names its statement. Each fact signs in a fresh user, connects, and
    // listens on the hub before it starts a query, so no message is missed.
    [Collection(ApiCollection.Name)]
    public class ResultSetNumberingTests
    {
        private readonly AppFixture _fixture;

        public ResultSetNumberingTests(AppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task Result_sets_are_numbered_per_run_and_name_their_statement()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            // The middle statement returns no columns, so it has no result set: the numbers must not skip.
            var run = await session.RunAsync(connectionId, "select 1 as a; do $$ begin end $$; select 2 as b;", hub);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            Assert.Equal(3, run.Statements.Count);
            Assert.Equal([0, 1], run.Batches.Select(batch => batch.GetProperty("resultSetIndex").GetInt32()).Distinct());
            Assert.All(run.Batches, batch =>
            {
                var resultSetIndex = batch.GetProperty("resultSetIndex").GetInt32();
                Assert.Equal(resultSetIndex == 0 ? 0 : 2, batch.GetProperty("statementIndex").GetInt32());
                Assert.Equal($"{run.ExecutionId}_{resultSetIndex}", batch.GetProperty("id").GetString());
            });
        }

        [Fact]
        public async Task A_plan_is_result_set_0_of_statement_0()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId, "select 1", hub, plan: "Estimate");

            var batch = Assert.Single(run.Batches);
            Assert.Equal(0, batch.GetProperty("resultSetIndex").GetInt32());
            Assert.Equal(0, batch.GetProperty("statementIndex").GetInt32());
        }
    }

    // A result stopped at the row limit (MaxRowsPerResultSet 60 in LimitsAppFixture) must not disturb the numbers of what
    // follows it.
    [Collection(LimitsCollection.Name)]
    public class ResultSetNumberingLimitTests
    {
        private readonly LimitsAppFixture _fixture;

        public ResultSetNumberingLimitTests(LimitsAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_result_stopped_at_the_row_limit_leaves_the_numbers_of_the_next_one_intact()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            var run = await session.RunAsync(connectionId, "select generate_series(1, 61); select 1;", hub);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            Assert.True(run.Finished.GetProperty("truncated").GetBoolean());
            Assert.Equal([0, 1], run.Batches.Select(batch => batch.GetProperty("resultSetIndex").GetInt32()).Distinct());
            Assert.Equal([0, 1], run.Batches.Select(batch => batch.GetProperty("statementIndex").GetInt32()).Distinct());
        }
    }
}
