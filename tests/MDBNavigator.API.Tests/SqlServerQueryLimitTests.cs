using MDBNavigator.API.Tests.Infrastructure;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The run limits a public demo sets (QueryExecution:MaxRowBytes, MaxRunSeconds, MaxRowsPerRun, MaxRowsPerResultSet),
    // scaled down in LimitsAppFixture, on MS SQL Server: the fixture's Limits app; mirrors QueryLimitTests. Each fact
    // signs in a fresh user, connects, and listens on the hub before it starts a query.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerQueryLimitTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerQueryLimitTests(SqlServerAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_large_text_value_keeps_its_beginning_and_says_it_was_cut()
        {
            var run = await RunAsync("select 1 as n, replicate(cast('x' as varchar(max)), 200000) as big, cast(1 as bit) as b");

            Assert.Equal("Completed", Status(run));
            var row = Assert.Single(Rows(run));
            Assert.Equal(1, row[0].GetInt32());
            Assert.Equal(new string('x', 1000) + "… [cut: 196 KB in total]", row[1].GetString());
            Assert.True(row[2].GetBoolean());
        }

        [Fact]
        public async Task Unicode_text_counts_two_bytes_a_character()
        {
            var run = await RunAsync("select replicate(cast(N'я' as nvarchar(max)), 40000) as big");

            Assert.Equal(new string('я', 1000) + "… [cut: 79 KB in total]", Assert.Single(Rows(run))[0].GetString());
        }

        [Fact]
        public async Task A_large_xml_value_is_cut_as_text()
        {
            var run = await RunAsync("select cast(replicate(cast(N'<a/>' as nvarchar(max)), 30000) as xml) as x");

            var text = Assert.Single(Rows(run))[0].GetString();
            Assert.StartsWith("<a /><a />", text);
            Assert.EndsWith("… [cut: 293 KB in total]", text);
        }

        [Fact]
        public async Task A_large_binary_value_shows_only_its_size()
        {
            var run = await RunAsync("select cast(replicate(cast('ab' as varchar(max)), 50000) as varbinary(max)) as bin");

            Assert.Equal("Completed", Status(run));
            Assert.Equal("[too large to show: 98 KB]", Assert.Single(Rows(run))[0].GetString());
        }

        [Fact]
        public async Task A_large_geometry_shows_only_its_size()
        {
            var run = await RunAsync(
                "select geometry::STGeomFromText('LINESTRING(' + (select string_agg(cast(concat(value, ' ', value) as varchar(max)), ',') from generate_series(1, 5000)) + ')', 0) as g");

            Assert.Equal("Completed", Status(run));
            Assert.Equal("[too large to show: 79 KB]", Assert.Single(Rows(run))[0].GetString());
        }

        [Fact]
        public async Task Small_values_are_never_cut()
        {
            // a fits in the row's 64 KB; b is 1 KB, which is never cut, although the row has no room left.
            var run = await RunAsync("select replicate(cast('a' as varchar(max)), 65000) as a, replicate(cast('b' as varchar(max)), 1000) as b, 7 as c");

            Assert.Equal("Completed", Status(run));
            var row = Assert.Single(Rows(run));
            Assert.Equal(new string('a', 65000), row[0].GetString());
            Assert.Equal(new string('b', 1000), row[1].GetString());
            Assert.Equal(7, row[2].GetInt32());
        }

        [Fact]
        public async Task Wide_rows_come_in_smaller_batches()
        {
            var run = await RunAsync("select replicate(cast('x' as varchar(max)), 30000) from generate_series(1, 50)");

            Assert.Equal("Completed", Status(run));
            Assert.Equal(50, Rows(run).Count);
            // 35 × 30,000 bytes is the first total of at least 1 MB (1,048,576), so the first batch ends there.
            Assert.Equal(2, run.Batches.Count);
            Assert.Equal(35, run.Batches[0].GetProperty("rows").GetArrayLength());
        }

        [Fact]
        public async Task A_run_stops_at_its_time_limit()
        {
            var run = await RunAsync("waitfor delay '00:05:00'");

            Assert.Equal("Failed", Status(run));
            Assert.Equal("Stopped after 3 seconds, this server's time limit for one run.", run.Finished.GetProperty("error").GetString());
            Assert.True(run.Finished.GetProperty("elapsedMs").GetInt64() < 8000);
        }

        // Batches that keep SQL Server busy and never wait: with SqlClient's asynchronous calls nothing stopped them
        // (SqlServerQueryRunner). The batch must be gone from the server too, not only the run from the hub.
        [Theory]
        [InlineData("declare @x float = 1; while 1 = 1 set @x = sqrt(@x) + 1", "None")]
        [InlineData("select 1 as a; declare @x float = 1; while 1 = 1 set @x = sqrt(@x) + 1", "None")]
        [InlineData("while 1 = 1 begin try declare @y int = 1 / 0 end try begin catch end catch", "None")]
        [InlineData("declare @t table (x int); while 1 = 1 insert @t values (1)", "None")]
        [InlineData("while 1 = 1 print 'x'", "None")]
        [InlineData("exec sp_executesql N'declare @x float = 1; while 1 = 1 set @x = sqrt(@x) + 1'", "None")]
        [InlineData("declare @x float = 1; while 1 = 1 set @x = sqrt(@x) + 1", "Analyze")]
        public async Task The_time_limit_also_stops_an_endless_loop(string loop, string plan)
        {
            var marker = $"loop_{Guid.NewGuid():N}";
            var run = await RunAsync($"/* {marker} */ {loop}", plan);

            Assert.Equal("Stopped after 3 seconds, this server's time limit for one run.", run.Finished.GetProperty("error").GetString());
            Assert.InRange(run.Finished.GetProperty("elapsedMs").GetInt64(), 0, 8000);
            var left = await RunAsync($"select count(*) from sys.dm_exec_requests r cross apply sys.dm_exec_sql_text(r.sql_handle) t where t.text like '%{marker}%' and r.session_id <> @@spid");
            Assert.Equal("[0]", left.Batches[0].GetProperty("rows")[0].GetRawText());
        }

        // The end of the value stays in SQL Server's buffer while the batch waits, so the limit comes while it is being read.
        [Theory]
        [InlineData("replicate(cast('x' as varchar(max)), 9000)")]
        [InlineData("cast(replicate(cast(N'<a/>' as nvarchar(max)), 9000) as xml)")]
        [InlineData("cast(replicate(cast('x' as varchar(max)), 9000) as varbinary(max))")]
        public async Task The_time_limit_also_stops_a_run_that_is_reading_a_long_value(string value)
        {
            var run = await RunAsync($"select {value} as v; waitfor delay '00:00:40'");

            Assert.Equal("Stopped after 3 seconds, this server's time limit for one run.", run.Finished.GetProperty("error").GetString());
            Assert.InRange(run.Finished.GetProperty("elapsedMs").GetInt64(), 0, 20_000);
        }

        [Fact]
        public async Task A_script_stops_after_more_rows_than_the_run_limit()
        {
            var run = await RunAsync("select value from generate_series(1, 60)\nGO\nselect value from generate_series(1, 60)\nGO\nselect 1");

            Assert.Equal("Failed", Status(run));
            Assert.Equal(
                "Statement 2 of 3 (line 3): Stopped after more than 100 rows in total, this server's row limit for one run; the rest of the script was not run.",
                run.Finished.GetProperty("error").GetString());
            Assert.Equal(2, run.Statements.Count);
            Assert.Equal(120, run.Finished.GetProperty("rowCount").GetInt32());
        }

        [Fact]
        public async Task One_result_at_the_row_limit_is_not_stopped()
        {
            var run = await RunAsync("select value from generate_series(1, 1000)");

            Assert.Equal("Completed", Status(run));
            Assert.True(run.Finished.GetProperty("truncated").GetBoolean());
            Assert.Equal(LimitsAppFixture.MaxRowsPerResultSet, run.Finished.GetProperty("rowCount").GetInt32());
        }

        // A plain SELECT is cancelled at the row limit, which is immediate: reading the millions of rows of this cross
        // join to their end would take longer than the run's 3 seconds, and the run would fail.
        [Fact]
        public async Task A_plain_select_is_cancelled_at_the_row_limit_and_the_script_goes_on()
        {
            var run = await RunAsync("select a.object_id from sys.all_objects a cross join sys.all_objects b cross join sys.all_objects c\nGO\nselect 1 as c");

            Assert.Equal("Completed", Status(run));
            var first = run.Batches.Last(batch => batch.GetProperty("resultSetIndex").GetInt32() == 0);
            Assert.True(first.GetProperty("truncated").GetBoolean());
            Assert.False(first.GetProperty("skippingRest").GetBoolean());
            Assert.Equal(61, run.Finished.GetProperty("rowCount").GetInt32());
        }

        [Fact]
        public async Task A_batch_of_more_than_one_select_is_read_to_its_end()
        {
            var run = await RunAsync("select value from generate_series(1, 5000); select 1 as c");

            Assert.Equal("Completed", Status(run));
            var first = run.Batches.Last(batch => batch.GetProperty("resultSetIndex").GetInt32() == 0);
            Assert.True(first.GetProperty("skippingRest").GetBoolean());
            Assert.Equal(1, Rows(run).Last()[0].GetInt32());
        }

        [Fact]
        public async Task A_select_inside_a_transaction_is_read_to_its_end()
        {
            var run = await RunAsync("begin transaction\nGO\nselect value from generate_series(1, 5000)\nGO\nselect @@trancount as open_transactions\nGO\ncommit");

            Assert.Equal("Completed", Status(run));
            var first = run.Batches.Last(batch => batch.GetProperty("resultSetIndex").GetInt32() == 0);
            Assert.True(first.GetProperty("skippingRest").GetBoolean());
            Assert.Equal(1, Rows(run).Last()[0].GetInt32());
        }

        private async Task<QueryRun> RunAsync(string sql, string plan = "None")
        {
            var (session, _, _) = await _fixture.Limits.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            return await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub, plan: plan);
        }

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private static List<JsonElement[]> Rows(QueryRun run) => run.Batches
            .SelectMany(batch => batch.GetProperty("rows").EnumerateArray())
            .Select(row => row.EnumerateArray().ToArray())
            .ToList();
    }
}
