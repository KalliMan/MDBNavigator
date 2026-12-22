using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.SharedKernel.Errors;
using MySqlConnector;

namespace MDBNavigator.API.Tests
{
    // The errors and warnings of MySQL and MariaDB name values ("Duplicate entry 'x' for key"): the user gets them, the log doesn't;
    // mirrors SqlServerLogTests. Written once, run against both servers.
    public abstract class MySqlLogTests
    {
        private readonly MySqlServerFixture _fixture;

        protected MySqlLogTests(MySqlServerFixture fixture) => _fixture = fixture;

        private async Task<QueryRun> RunAsync(string sql)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(
                MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword, MySqlServerFixture.RunDatabase));
            await using var hub = await session.ListenAsync();
            return await MySqlServerFixture.RunAsync(session, connectionId, sql, hub, MySqlServerFixture.RunDatabase);
        }

        [Fact]
        public async Task A_rows_value_in_an_error_is_never_logged()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            var log = _fixture.App.Factory.Log;
            var table = $"log_{Guid.NewGuid():N}";
            var value = $"secret-{Guid.NewGuid():N}";

            // In two parts, as the text of a query could be logged some day.
            var run = await RunAsync($"create table {table} (v varchar(60) primary key); insert into {table} values (concat('{value[..20]}', '{value[20..]}')); insert into {table} values (concat('{value[..20]}', '{value[20..]}'))");

            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.Contains(value, run.Finished.GetProperty("error").GetString());
            Assert.Contains("MySqlStatementException 1062", Assert.Single(log.With(run.ExecutionId)));
            Assert.Empty(log.With(value));
        }

        [Fact]
        public async Task A_rows_value_in_a_warning_is_never_logged()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            var log = _fixture.App.Factory.Log;
            var table = $"log_{Guid.NewGuid():N}";
            var value = $"secret-{Guid.NewGuid():N}";

            var run = await RunAsync($"create table {table} (n int); insert ignore into {table} values ('{value}')");

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var notice = Assert.Single(run.Notices!);
            Assert.StartsWith("1366: ", notice.GetProperty("message").GetString());
            Assert.Contains(value, notice.GetProperty("message").GetString());
            Assert.Empty(log.With(value));
        }

        // No server answered, so there is no SQLSTATE: the log names the driver's number.
        [Fact]
        public async Task A_connection_that_was_refused_is_logged_with_the_drivers_number()
        {
            await using var connection = new MySqlConnection("Server=127.0.0.1;Port=1;User ID=x;Password=x;Pooling=false;Connection Timeout=5");

            var error = await Assert.ThrowsAsync<MySqlException>(() => connection.OpenAsync());

            Assert.StartsWith("MySqlException 1042", LoggedError.Summary(error));
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlLogTestsOnMySql : MySqlLogTests
    {
        public MySqlLogTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlLogTestsOnMariaDb : MySqlLogTests
    {
        public MySqlLogTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
