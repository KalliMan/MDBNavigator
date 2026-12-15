using MDBNavigator.API.Tests.Infrastructure;

namespace MDBNavigator.API.Tests
{
    // Result sets are numbered per run, and each names its batch, also when a batch returns several; mirrors
    // ResultSetNumberingTests. Each fact signs in a fresh user, connects, and listens on the hub before it starts a query.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerResultSetNumberingTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerResultSetNumberingTests(SqlServerAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task Result_sets_are_numbered_per_run_and_name_their_batch()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            // The middle batch returns no columns, so it has no result set: the numbers must not skip.
            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select 1 as a; select 2 as b\nGO\ndeclare @x int\nGO\nselect 3 as c", hub);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            Assert.Equal(3, run.Statements.Count);
            Assert.Equal([0, 1, 2], run.Batches.Select(batch => batch.GetProperty("resultSetIndex").GetInt32()));
            Assert.Equal([0, 0, 2], run.Batches.Select(batch => batch.GetProperty("statementIndex").GetInt32()));
            Assert.All(run.Batches, batch =>
                Assert.Equal($"{run.ExecutionId}_{batch.GetProperty("resultSetIndex").GetInt32()}", batch.GetProperty("id").GetString()));
        }
    }

    // A result stopped at the row limit (MaxRowsPerResultSet 60 in LimitsAppFixture) must not disturb the numbers of what
    // follows it, whether its batch was cancelled or read to its end.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerResultSetNumberingLimitTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerResultSetNumberingLimitTests(SqlServerAppFixture fixture) => _fixture = fixture;

        [Theory]
        [InlineData("select value from generate_series(1, 61)\nGO\nselect 1", 1)]
        [InlineData("select value from generate_series(1, 61); select 1", 0)]
        public async Task A_result_stopped_at_the_row_limit_leaves_the_numbers_of_the_next_one_intact(string sql, int nextStatementIndex)
        {
            var (session, _, _) = await _fixture.Limits.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            Assert.True(run.Finished.GetProperty("truncated").GetBoolean());
            Assert.Equal([0, 1], run.Batches.Select(batch => batch.GetProperty("resultSetIndex").GetInt32()).Distinct());
            Assert.Equal([0, nextStatementIndex], run.Batches.Select(batch => batch.GetProperty("statementIndex").GetInt32()));
        }
    }
}
