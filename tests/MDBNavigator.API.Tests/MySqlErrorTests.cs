using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.MySql;
using MySqlConnector;

namespace MDBNavigator.API.Tests
{
    // The words and the place of MySQL's and MariaDB's errors, and the kind each number gets for the demo's count (plan 2.10c).
    // Written once, run against both servers.
    public abstract class MySqlErrorTests
    {
        private readonly MySqlServerFixture _fixture;

        protected MySqlErrorTests(MySqlServerFixture fixture) => _fixture = fixture;

        private async Task<QueryRun> RunAsync(string sql)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(
                MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword, MySqlServerFixture.RunDatabase));
            await using var hub = await session.ListenAsync();
            return await MySqlServerFixture.RunAsync(session, connectionId, sql, hub, MySqlServerFixture.RunDatabase);
        }

        private static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        private static int? ErrorOffset(QueryRun run)
            => run.Finished.GetProperty("errorOffset") is { ValueKind: System.Text.Json.JsonValueKind.Number } offset ? offset.GetInt32() : null;

        [Fact]
        public async Task A_syntax_error_names_its_statement_and_is_marked_in_the_script()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            const string script = "select 1;\nselect *\n  frm t";

            var run = await RunAsync(script);

            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.StartsWith("Statement 2 of 2 (line 2): Error 1064 (42000): ", Error(run));
            Assert.Equal(script.IndexOf("frm", StringComparison.Ordinal), ErrorOffset(run));
        }

        [Fact]
        public async Task A_syntax_error_in_text_that_a_statement_runs_from_elsewhere_has_no_place()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var prepared = await RunAsync("set @q = 's frm'; prepare s from @q");
            Assert.StartsWith("Statement 2 of 2 (line 1): Error 1064", Error(prepared));
            Assert.Null(ErrorOffset(prepared));

            // One statement under DELIMITER: its CALL runs the text of a prepared statement, with a mistake in it.
            var called = await RunAsync(
                "DELIMITER $$\ncreate procedure pz() begin prepare s from 'select 1 +'; end;\ncall pz();\nselect 1\n$$");
            Assert.Contains("Error 1064", Error(called));
            Assert.Null(ErrorOffset(called));
        }

        [Fact]
        public async Task The_semicolon_before_a_delimiter_is_not_part_of_the_place()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            const string script = "DELIMITER $$\nselect * frm t;\n$$\n";

            var run = await RunAsync(script);

            Assert.Contains("Error 1064", Error(run));
            Assert.Equal(script.IndexOf("frm", StringComparison.Ordinal), ErrorOffset(run));
        }

        // The text in the server's message is cut at 80 bytes: MySQL in the middle of a character, MariaDB after a whole one.
        [Fact]
        public async Task A_long_text_cut_by_the_server_is_still_found_and_the_error_is_not_listed_twice()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            var script = $"select * frm at where b = '{new string('漢', 60)}'";

            var run = await RunAsync(script);

            Assert.Contains("Error 1064", Error(run));
            Assert.Equal(script.IndexOf("frm", StringComparison.Ordinal), ErrorOffset(run));
            // On MySQL the error's text and the one in the server's list differ in the last character.
            Assert.Empty(run.Notices!);
        }

        // The driver's own exception, as the server fails the last statement; the kind the describer gives it.
        private async Task AssertFailsAsync(string user, string? password, int number, DatabaseErrorKind kind, int commandTimeout, params string[] statements)
        {
            await using var connection = new MySqlConnection(
                $"Server={_fixture.Host};Port={_fixture.Port};User ID={user};Password={password};Pooling=false;Default Command Timeout={commandTimeout}");
            await connection.OpenAsync();
            foreach (var sql in statements[..^1])
            {
                await using var before = new MySqlCommand(sql, connection);
                await before.ExecuteNonQueryAsync();
            }
            await using var failing = new MySqlCommand(statements[^1], connection);

            var error = await Assert.ThrowsAsync<MySqlException>(() => failing.ExecuteNonQueryAsync());

            Assert.Equal(number, error.Number);
            Assert.Equal(kind, new MySqlErrorDescriber().Classify(error));
        }

        [Fact]
        public Task A_database_without_a_right_is_1044()
            => AssertFailsAsync(MySqlServerFixture.NothingUser, MySqlServerFixture.NothingPassword, 1044, DatabaseErrorKind.PermissionDenied, 30, "use mysql");

        [Fact]
        public Task A_table_without_a_right_is_1142()
            => AssertFailsAsync(MySqlServerFixture.NothingUser, MySqlServerFixture.NothingPassword, 1142, DatabaseErrorKind.PermissionDenied, 30,
                "select * from smoke.smoke_items");

        [Fact]
        public Task A_column_without_a_right_is_1143()
            => AssertFailsAsync(MySqlServerFixture.LimitedUser, MySqlServerFixture.LimitedPassword, 1143, DatabaseErrorKind.PermissionDenied, 30,
                "select name from smoke.smoke_items");

        // The server says the same for a procedure that doesn't exist, so it isn't counted (decision 11).
        [Fact]
        public Task A_procedure_without_a_right_is_1370_and_not_counted()
            => AssertFailsAsync(MySqlServerFixture.NothingUser, MySqlServerFixture.NothingPassword, 1370, DatabaseErrorKind.Other, 30,
                "call smoke.smoke_noop()");

        [Fact]
        public Task A_global_setting_without_a_right_is_1227()
            => AssertFailsAsync(MySqlServerFixture.NothingUser, MySqlServerFixture.NothingPassword, 1227, DatabaseErrorKind.PermissionDenied, 30,
                "set global max_connections = 5");

        [Fact]
        public async Task A_write_in_a_read_only_transaction_is_1792()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            await AssertFailsAsync(MySqlServerFixture.WriterUser, MySqlServerFixture.WriterPassword, 1792, DatabaseErrorKind.PermissionDenied, 30,
                "start transaction read only", "insert into run_tests.written values (1)");
        }

        // With a condition: MySQL lets a plain count(*) over a cross join pass (it counts from the indexes). After ANALYZE: the server
        // judges by its statistics, which a table that was just filled may not have yet.
        [Fact]
        public async Task A_join_that_is_too_big_is_1104()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            await AssertFailsAsync(MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword, 1104, DatabaseErrorKind.LimitReached, 30,
                "analyze table run_tests.big", "set max_join_size = 100", "set sql_big_selects = 0",
                "select count(*) from run_tests.big a, run_tests.big b where a.s = b.s");
        }

        // MySQL 3024 and MariaDB 1969.
        [Fact]
        public async Task A_statement_over_the_servers_time_limit_is_LimitReached()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            await AssertFailsAsync(MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword, _fixture.IsMariaDb ? 1969 : 3024, DatabaseErrorKind.LimitReached, 30,
                _fixture.IsMariaDb ? "set max_statement_time = 0.2" : "set max_execution_time = 200",
                "select count(*) from run_tests.big a, run_tests.big b, run_tests.big c where a.id + b.id + c.id = 1");
        }

        [Fact]
        public async Task A_lock_wait_that_times_out_is_1205()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var holder = new MySqlConnection(
                $"Server={_fixture.Host};Port={_fixture.Port};User ID={MySqlServerFixture.RootUser};Password={MySqlServerFixture.RootPassword};Pooling=false");
            await holder.OpenAsync();
            foreach (var sql in new[] { "start transaction", "update run_tests.big set s = 'held' where id = 1" })
            {
                await using var command = new MySqlCommand(sql, holder);
                await command.ExecuteNonQueryAsync();
            }

            await AssertFailsAsync(MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword, 1205, DatabaseErrorKind.LimitReached, 30,
                "set innodb_lock_wait_timeout = 1", "update run_tests.big set s = 'waiting' where id = 1");
        }

        // The driver's own timeout has no SQLSTATE, only the number -1.
        [Fact]
        public async Task The_command_timeout_is_minus_1()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            await AssertFailsAsync(MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword, -1, DatabaseErrorKind.LimitReached, 1,
                "select count(*) from run_tests.big a, run_tests.big b, run_tests.big c where a.id + b.id + c.id = 1");
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlErrorTestsOnMySql : MySqlErrorTests
    {
        public MySqlErrorTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlErrorTestsOnMariaDb : MySqlErrorTests
    {
        public MySqlErrorTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
