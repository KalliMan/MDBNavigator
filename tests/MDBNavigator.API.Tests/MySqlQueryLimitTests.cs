using MDBNavigator.API.Tests.Infrastructure;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The run limits a public demo sets (QueryExecution:MaxRowBytes, MaxRunSeconds, MaxRowsPerRun, MaxRowsPerResultSet), scaled
    // down in LimitsAppFixture, on MySQL and MariaDB: the fixture's Limits app; mirrors SqlServerQueryLimitTests. Written once, run
    // against both servers. Each fact signs in a fresh user, connects, and listens on the hub before it starts a query. The objects
    // are those of CreateRunDatabaseAsync; the facts connect as WriterUser in RunDatabase unless they say otherwise.
    // A statement is stopped at the row limit only when the app knows that this undoes nothing (MySqlStatementRules): the facts
    // on skippingRest check that what a function wrote stayed, and a stopped statement is one whose rest isn't being read.
    public abstract class MySqlQueryLimitTests
    {
        private const string TimeLimitMessage = "Stopped after 3 seconds, this server's time limit for one run.";
        private const string GaveUp = "The server didn't stop the statement within 10 seconds, so its connection was given up. "
            + "The server may go on with the statement, and what it changes may stay.";

        private readonly MySqlServerFixture _fixture;

        protected MySqlQueryLimitTests(MySqlServerFixture fixture) => _fixture = fixture;

        private async Task<QueryRun> RunAsync(string sql, string user = MySqlServerFixture.WriterUser, string password = MySqlServerFixture.WriterPassword,
            string database = MySqlServerFixture.RunDatabase)
        {
            var (session, _, _) = await _fixture.Limits.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(user, password, database));
            await using var hub = await session.ListenAsync();
            return await MySqlServerFixture.RunAsync(session, connectionId, sql, hub, database);
        }

        private Task<QueryRun> RunAsRootAsync(string sql, string database = MySqlServerFixture.RunDatabase)
            => RunAsync(sql, MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword, database);

        private Task<QueryRun> RunAsRoleUserAsync(string sql) => RunAsync(sql, MySqlServerFixture.RoleUser, MySqlServerFixture.RolePassword);

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        private static List<JsonElement[]> Rows(QueryRun run) => run.Batches
            .SelectMany(batch => batch.GetProperty("rows").EnumerateArray())
            .Select(row => row.EnumerateArray().ToArray())
            .ToList();

        // The last batch of the result set: it says whether the set was cut and whether its rest was read away.
        private static JsonElement LastBatch(QueryRun run, int resultSetIndex)
            => run.Batches.Last(batch => batch.GetProperty("resultSetIndex").GetInt32() == resultSetIndex);

        private async Task<long> WrittenAsync() => await _fixture.ScalarAsync($"select count(*) from {MySqlServerFixture.RunDatabase}.written");

        [Fact]
        public async Task A_large_text_value_keeps_its_beginning_and_says_it_was_cut()
        {
            var run = await RunAsRootAsync("select 1 as n, repeat('x', 200000) as big, 5 as m", MySqlServerFixture.Database);

            Assert.Equal("Completed", Status(run));
            var row = Assert.Single(Rows(run));
            Assert.Equal(new string('x', 1000) + "… [cut: 196 KB in total]", row[1].GetString());
            Assert.Equal(1, Number(row[0]));
            Assert.Equal(5, Number(row[2]));
        }

        [Fact]
        public async Task Unicode_text_counts_its_bytes_in_UTF8()
        {
            var run = await RunAsRootAsync("select repeat('я', 40000) as big", MySqlServerFixture.Database);

            Assert.Equal(new string('я', 1000) + "… [cut: 79 KB in total]", Assert.Single(Rows(run))[0].GetString());
        }

        [Fact]
        public async Task A_large_binary_value_shows_only_its_size()
        {
            var run = await RunAsRootAsync("select cast(repeat('ab', 50000) as binary) as bin", MySqlServerFixture.Database);

            Assert.Equal("Completed", Status(run));
            Assert.Equal("[too large to show: 98 KB]", Assert.Single(Rows(run))[0].GetString());
        }

        [Fact]
        public async Task Small_values_are_never_cut()
        {
            // a fits in the row's 64 KB; b is 1,000 bytes, which is never cut, although the row has no room left.
            var run = await RunAsRootAsync("select repeat('a', 65000) as a, repeat('b', 1000) as b, 7 as c", MySqlServerFixture.Database);

            Assert.Equal("Completed", Status(run));
            var row = Assert.Single(Rows(run));
            Assert.Equal(new string('a', 65000), row[0].GetString());
            Assert.Equal(new string('b', 1000), row[1].GetString());
            Assert.Equal(7, Number(row[2]));
        }

        [Fact]
        public async Task Wide_rows_come_in_smaller_batches()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("select repeat('x', 30000) from big limit 50");

            Assert.Equal("Completed", Status(run));
            Assert.Equal(50, Rows(run).Count);
            // 35 × 30,000 bytes is the first total of at least 1 MB (1,048,576), so the first batch ends there.
            Assert.Equal(2, run.Batches.Count);
            Assert.Equal(35, run.Batches[0].GetProperty("rows").GetArrayLength());
        }

        [Fact]
        public async Task A_plain_select_is_stopped_at_the_row_limit_and_the_script_goes_on()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("select id from big; select 1 as c");

            Assert.Equal("Completed", Status(run));
            var first = LastBatch(run, 0);
            Assert.True(first.GetProperty("truncated").GetBoolean());
            Assert.False(first.GetProperty("skippingRest").GetBoolean());
            Assert.Equal(LimitsAppFixture.MaxRowsPerResultSet + 1, run.Finished.GetProperty("rowCount").GetInt32());
            Assert.Equal(1, Number(Rows(run).Last()[0]));
        }

        // Under a limit of 0 the look-ups over a second connection would get no row without a LIMIT of their own: then nothing
        // would be stopped at the row limit, or a view that writes would be.
        [Fact]
        public async Task A_servers_row_limit_of_0_does_not_change_what_is_stopped_at_the_row_limit()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var limit = await new MySqlCopyServer(_fixture.Host, _fixture.Port, _fixture.IsMariaDb).WithGlobalAsync("sql_select_limit", "0");

            // The statements' own LIMIT goes before the server's.
            var stopped = await RunAsync("select a.id from big a, big b, big c limit 1000000000");
            var readOn = await RunAsync("select id from noting limit 5000");

            Assert.Equal("Completed", Status(stopped));
            Assert.False(LastBatch(stopped, 0).GetProperty("skippingRest").GetBoolean());
            Assert.Equal("Completed", Status(readOn));
            Assert.True(LastBatch(readOn, 0).GetProperty("skippingRest").GetBoolean());
            Assert.Equal(1000, await _fixture.ScalarAsync($"select count(*) from {MySqlServerFixture.RunDatabase}.written limit 1"));
        }

        // Reading the 10^9 rows of this join to their end would take far longer than the run's 3 seconds, so only a stop at the
        // limit, with the server really ending the statement, lets the run complete. The 1,000 rows of the facts above are read
        // by the server before the stop arrives, so they don't prove it.
        [Fact]
        public async Task A_plain_select_that_the_server_could_not_finish_is_stopped_at_the_row_limit()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("select a.id from big a, big b, big c; select 1 as c");

            Assert.Equal("Completed", Status(run));
            var first = LastBatch(run, 0);
            Assert.True(first.GetProperty("truncated").GetBoolean());
            Assert.False(first.GetProperty("skippingRest").GetBoolean());
            Assert.Equal(LimitsAppFixture.MaxRowsPerResultSet, run.Batches
                .Where(batch => batch.GetProperty("resultSetIndex").GetInt32() == 0)
                .Sum(batch => batch.GetProperty("rows").GetArrayLength()));
            Assert.Equal(LimitsAppFixture.MaxRowsPerResultSet + 1, run.Finished.GetProperty("rowCount").GetInt32());
            Assert.Equal(1, Number(Rows(run).Last()[0]));
        }

        // KILL QUERY ends only the statement: what the transaction has done so far stays.
        [Fact]
        public async Task A_plain_select_inside_a_transaction_is_stopped_and_what_the_transaction_did_stays()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("start transaction; insert into written values (301); select id from big; commit");

            Assert.Equal("Completed", Status(run));
            var first = LastBatch(run, 0);
            Assert.True(first.GetProperty("truncated").GetBoolean());
            Assert.False(first.GetProperty("skippingRest").GetBoolean());
            Assert.Equal(1, await _fixture.ScalarAsync($"select count(*) from {MySqlServerFixture.RunDatabase}.written where id = 301"));
        }

        [Fact]
        public async Task A_plain_select_of_a_user_with_a_role_is_stopped_when_it_is_the_first_statement()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsRoleUserAsync("select id from big");

            Assert.Equal("Completed", Status(run));
            Assert.False(LastBatch(run, 0).GetProperty("skippingRest").GetBoolean());
        }

        // Stopping a statement that calls a function which writes would undo what it wrote, without a word (InnoDB). So these are
        // read to their end, and the rows they wrote are all there.
        [Theory]
        [InlineData("select note_down(id) from big")]
        [InlineData("select `note_down` (id) from big")]
        [InlineData("select * from noting")]
        [InlineData("select id from run_tests.2024")]
        [InlineData("select @a := id from big")]
        public async Task A_select_that_could_write_is_read_to_its_end(string sql)
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync(sql);

            Assert.Equal("Completed", Status(run));
            var first = LastBatch(run, 0);
            Assert.True(first.GetProperty("truncated").GetBoolean());
            Assert.True(first.GetProperty("skippingRest").GetBoolean());
            if (sql.Contains("note_down") || sql.Contains("noting") || sql.Contains("2024"))
            {
                Assert.Equal(1000, await WrittenAsync());
            }
        }

        // The splitter reads the script by the mode the session had when it started, so after SET sql_mode the string below ends
        // where the server's doesn't, and the call is hidden in what the splitter takes for a string. The statements before the
        // one at the limit must be of a kind that can't change that (KeepsSession), so this is read to its end all the same.
        [Fact]
        public async Task A_select_after_SET_sql_mode_is_read_to_its_end()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("set sql_mode = 'NO_BACKSLASH_ESCAPES'; select 'a\\' as a, note_down(id), 'b' as b from big");

            Assert.Equal("Completed", Status(run));
            Assert.True(LastBatch(run, 0).GetProperty("skippingRest").GetBoolean());
            Assert.Equal(1000, await WrittenAsync());
        }

        [Fact]
        public async Task A_select_that_locks_rows_is_read_to_its_end()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("start transaction; select id from big lock in share mode");

            Assert.Equal("Completed", Status(run));
            Assert.True(LastBatch(run, 0).GetProperty("skippingRest").GetBoolean());
        }

        // A role can be switched on by an earlier statement (a function can do it), and the second connection wouldn't see the views it
        // opens. A user who has a role that a new session hasn't switched on is read to the end after the first statement.
        [Theory]
        [InlineData("select 1; select id from big", 1)]
        [InlineData("set role run_role; select id from noting", 0)]
        public async Task A_user_with_a_role_that_is_not_switched_on_is_read_to_the_end_after_the_first_statement(string sql, int resultSetIndex)
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsRoleUserAsync(sql);

            Assert.Equal("Completed", Status(run));
            Assert.True(LastBatch(run, resultSetIndex).GetProperty("skippingRest").GetBoolean());
        }

        // Under another DELIMITER one statement can hold several, and the server runs both: stopped, the INSERT would never run.
        [Fact]
        public async Task Several_statements_under_another_delimiter_are_read_to_the_end_and_all_run()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("delimiter $$\nselect id from big; insert into written values (77) $$");

            Assert.Equal("Completed", Status(run));
            Assert.True(LastBatch(run, 0).GetProperty("skippingRest").GetBoolean());
            Assert.Equal(1, await _fixture.ScalarAsync($"select count(*) from {MySqlServerFixture.RunDatabase}.written where id = 77"));
        }

        // Each result of a CALL has the limit of its own, and the next one still comes. The procedure is made by the script
        // itself, with the DELIMITER of the mysql client.
        [Fact]
        public async Task Each_result_of_a_procedure_has_its_own_limit()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsRootAsync(
                "delimiter $$\ncreate procedure big_two() begin select id from big; select id from big limit 3; end$$\ndelimiter ;\ncall big_two();\ndrop procedure big_two");

            Assert.Equal("Completed", Status(run));
            Assert.True(LastBatch(run, 0).GetProperty("truncated").GetBoolean());
            Assert.False(LastBatch(run, 1).GetProperty("truncated").GetBoolean());
            Assert.Equal(LimitsAppFixture.MaxRowsPerResultSet + 3, run.Finished.GetProperty("rowCount").GetInt32());
        }

        [Fact]
        public async Task A_run_stops_at_its_time_limit()
        {
            var run = await RunAsRootAsync("select sleep(30)", MySqlServerFixture.Database);

            Assert.Equal("Failed", Status(run));
            Assert.Equal(TimeLimitMessage, Error(run));
            Assert.True(run.Finished.GetProperty("elapsedMs").GetInt64() < 8000);
        }

        // hold() is root's: while it runs the server refuses KILL QUERY and KILL. The app tries again until it returns, then the
        // session is ended. Nothing was given up, so the message has no second line.
        [Fact]
        public async Task The_time_limit_also_ends_a_query_that_calls_a_function_of_another_owner()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("select hold(1, 60), sleep(30)");

            Assert.Equal("Failed", Status(run));
            Assert.Equal(TimeLimitMessage, Error(run));
        }

        [Fact]
        public async Task The_time_limit_and_a_server_that_does_not_stop_say_both()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("call slow(16)");

            Assert.Equal("Failed", Status(run));
            Assert.Equal($"{TimeLimitMessage}\n{GaveUp}", Error(run));
            Assert.True(await _fixture.NothingRunsAsync(MySqlServerFixture.WriterUser, TimeSpan.FromSeconds(10)), "The procedure is still running.");
        }

        [Fact]
        public async Task A_script_stops_after_more_rows_than_the_run_limit()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("select id from big limit 60;\nselect id from big limit 60;\nselect 1");

            Assert.Equal("Failed", Status(run));
            Assert.Equal(
                "Statement 2 of 3 (line 2): Stopped after more than 100 rows in total, this server's row limit for one run; the rest of the script was not run.",
                Error(run));
            Assert.Equal(2, run.Statements.Count);
            Assert.Equal(120, run.Finished.GetProperty("rowCount").GetInt32());
        }

        // The run's row limit ends it like the time limit does, so a statement the server doesn't stop is given up too: then the
        // message names the row limit, not the time limit.
        [Fact]
        public async Task The_run_limit_and_a_server_that_does_not_stop_say_both()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("call rows_then_slow()");

            Assert.Equal("Failed", Status(run));
            Assert.Equal(
                "Stopped after more than 100 rows in total, this server's row limit for one run; the rest of the script was not run.\n" + GaveUp,
                Error(run));
            Assert.True(await _fixture.NothingRunsAsync(MySqlServerFixture.WriterUser, TimeSpan.FromSeconds(15)), "The procedure is still running.");
        }

        [Fact]
        public async Task One_result_at_the_row_limit_is_not_stopped()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("select id from big limit 60");

            Assert.Equal("Completed", Status(run));
            Assert.False(run.Finished.GetProperty("truncated").GetBoolean());
            Assert.Equal(LimitsAppFixture.MaxRowsPerResultSet, run.Finished.GetProperty("rowCount").GetInt32());
        }

        // The same number whichever server wrote it: a string for a bigint, a number for an int.
        private static long Number(JsonElement value) => value.ValueKind == JsonValueKind.String ? long.Parse(value.GetString()!) : value.GetInt64();
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlQueryLimitTestsOnMySql : MySqlQueryLimitTests
    {
        public MySqlQueryLimitTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlQueryLimitTestsOnMariaDb : MySqlQueryLimitTests
    {
        public MySqlQueryLimitTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
