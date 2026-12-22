using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.MySql;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Running scripts on MySQL and MariaDB; mirrors SqlServerQueryTests. Written once, run against both servers. Each fact signs in
    // a fresh user, connects, and listens on the hub before it starts a query, so no message is missed. The objects the facts run
    // against (CreateRunDatabaseAsync) are made by each fact that needs them, as WriterUser in RunDatabase unless it says otherwise.
    // A number from an expression is a string on one server and a number on the other (select 1 is a bigint on MySQL and an
    // int on MariaDB), so facts compare numbers through Number, and literals only from a table's columns.
    public abstract class MySqlQueryTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan CancelTimeout = TimeSpan.FromSeconds(30);
        // What the app waits before it gives a connection up, and a little more.
        private static readonly TimeSpan GiveUpTime = TimeSpan.FromSeconds(10);

        private readonly MySqlServerFixture _fixture;

        protected MySqlQueryTests(MySqlServerFixture fixture) => _fixture = fixture;

        // One signed-in tab with its connection and hub, for the facts that run more than once or stop a run.
        private sealed class Tab : IAsyncDisposable
        {
            private readonly ApiSession _session;
            private readonly HubListener _hub;
            private readonly string _connectionId;
            private readonly string _database;

            private Tab(ApiSession session, HubListener hub, string connectionId, string database)
            {
                _session = session;
                _hub = hub;
                _connectionId = connectionId;
                _database = database;
            }

            public static async Task<Tab> OpenAsync(MySqlServerFixture fixture, string user, string? password, string database)
            {
                var (session, _, _) = await fixture.App.NewUserAsync();
                var connectionId = await fixture.ConnectAsync(session, fixture.ConnectBody(user, password, database));
                return new Tab(session, await session.ListenAsync(), connectionId, database);
            }

            public Task<QueryRun> RunAsync(string sql) => MySqlServerFixture.RunAsync(_session, _connectionId, sql, _hub, _database);

            // Starts a run and waits until its first statement has begun.
            public async Task<string> StartAsync(string sql)
            {
                var executionId = Guid.NewGuid().ToString();
                await MySqlServerFixture.PostExecuteAsync(_session, _connectionId, sql, executionId, _database).ShouldBeAsync(HttpStatusCode.Accepted);
                await _hub.WaitForStatementStartedAsync(executionId, Timeout);
                return executionId;
            }

            // Presses Stop; how long the run took to end, and its CommandFinished.
            public async Task<(JsonElement Finished, TimeSpan Took)> StopAsync(string executionId)
            {
                var clock = Stopwatch.StartNew();
                await _session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
                var finished = await _hub.WaitForFinishedAsync(executionId, CancelTimeout);
                return (finished, clock.Elapsed);
            }

            public async ValueTask DisposeAsync()
            {
                await _hub.DisposeAsync();
                _session.Dispose();
            }
        }

        private Task<Tab> WriterAsync() => Tab.OpenAsync(_fixture, MySqlServerFixture.WriterUser, MySqlServerFixture.WriterPassword, MySqlServerFixture.RunDatabase);

        private Task<Tab> RootAsync(string database = MySqlServerFixture.RunDatabase)
            => Tab.OpenAsync(_fixture, MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword, database);

        private Task<Tab> RoleUserAsync() => Tab.OpenAsync(_fixture, MySqlServerFixture.RoleUser, MySqlServerFixture.RolePassword, MySqlServerFixture.RunDatabase);

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        private static List<JsonElement[]> Rows(QueryRun run) => run.Batches
            .SelectMany(batch => batch.GetProperty("rows").EnumerateArray())
            .Select(row => row.EnumerateArray().ToArray())
            .ToList();

        // The same number whichever server wrote it: a string for a bigint, a number for an int.
        private static long Number(JsonElement value) => value.ValueKind == JsonValueKind.String ? long.Parse(value.GetString()!) : value.GetInt64();

        private static string Text(JsonElement value) => value.GetRawText();

        private async Task<long> WrittenAsync(int id) => await _fixture.ScalarAsync($"select count(*) from {MySqlServerFixture.RunDatabase}.written where id = {id}");

        [Fact]
        public async Task A_select_streams_its_rows_and_finishes()
        {
            await using var tab = await RootAsync(MySqlServerFixture.Database);

            var run = await tab.RunAsync("select id, name, note from smoke_items order by id");

            Assert.Equal("Completed", Status(run));
            Assert.Equal(2, run.Finished.GetProperty("rowCount").GetInt32());
            Assert.Equal(JsonValueKind.Null, run.Finished.GetProperty("error").ValueKind);
            Assert.Equal(JsonValueKind.Null, run.Finished.GetProperty("errorOffset").ValueKind);

            var fields = run.Batches[0].GetProperty("fields").EnumerateArray().ToArray();
            Assert.Equal(["id", "name", "note"], fields.Select(field => field.GetProperty("fieldName").GetString()));
            Assert.Equal(["Number", "Text", "Text"], fields.Select(field => field.GetProperty("category").GetString()));
            Assert.Equal(["int", "varchar", "text"], fields.Select(field => field.GetProperty("dataTypeName").GetString()));
            Assert.Equal(["[1,\"one\",null]", "[2,\"two\",\"x\"]"], Rows(run).Select(RowText));
        }

        private static string RowText(JsonElement[] row) => "[" + string.Join(",", row.Select(Text)) + "]";

        [Fact]
        public async Task A_script_runs_statement_by_statement()
        {
            await using var tab = await RootAsync(MySqlServerFixture.Database);

            var run = await tab.RunAsync("select 1 as a;\nset @a = 1;\nselect id from smoke_items order by id");

            Assert.Equal("Completed", Status(run));
            Assert.Equal(3, run.Statements.Count);
            Assert.All(run.Statements, statement => Assert.Equal(3, statement.GetProperty("statementCount").GetInt32()));
            Assert.Equal([1, 2, 3], run.StatementResults!.Select(result => result.GetProperty("line").GetInt32()));
            Assert.Equal([0, 15, 27], run.StatementResults!.Select(result => result.GetProperty("offset").GetInt32()));
            Assert.Equal([1, 0, 2], run.StatementResults!.Select(result => result.GetProperty("rowCount").GetInt32()));
            // SET counts nothing: the Messages tab says "Done".
            Assert.Equal([-1, -1, -1], run.StatementResults!.Select(result => result.GetProperty("recordsAffected").GetInt32()));
            Assert.Equal([1, 0, 1], run.StatementResults!.Select(result => result.GetProperty("resultSetCount").GetInt32()));
        }

        [Fact]
        public async Task A_procedure_can_return_several_result_sets()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var run = await tab.RunAsync("call two_results();\nselect 1 as c");

            Assert.Equal("Completed", Status(run));
            Assert.Equal([0, 1, 2], run.Batches.Select(batch => batch.GetProperty("resultSetIndex").GetInt32()));
            Assert.Equal([0, 0, 1], run.Batches.Select(batch => batch.GetProperty("statementIndex").GetInt32()));
            Assert.Equal(["id", "id,s", "c"], run.Batches.Select(batch =>
                string.Join(",", batch.GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("fieldName").GetString()))));
            Assert.Equal(2, run.StatementResults![0].GetProperty("resultSetCount").GetInt32());
            Assert.Equal(3, run.StatementResults![0].GetProperty("rowCount").GetInt32());
        }

        [Fact]
        public async Task Each_type_arrives_in_its_JSON_form()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();
            // sql_mode '' first: the zero dates. MariaDB has more types than MySQL; MySQL's vector needs 9.0, and the server of
            // these tests is 8.4, so MySqlCellValueTests covers it.
            var maria = _fixture.IsMariaDb;
            var script = $$"""
                set sql_mode = '';
                create temporary table kinds (
                    ti tinyint, tu tinyint unsigned, si smallint, mi mediumint, i int, iu int unsigned, bi bigint, bu bigint unsigned,
                    d decimal(10,2), dbig decimal(65,30), f float, db double, b bit(64), y year,
                    dt date, dz date, dtm datetime(6), dtz datetime, ts timestamp(3) null, t time(6), t2 time(6), t3 time,
                    c char(4), vc varchar(20), tx text, e enum('A','b'), st set('x','y'), bn binary(2), vb varbinary(4), bl blob,
                    js json, g geometry, nul int{{(maria ? ", id uuid, v4 inet4, v6 inet6, vec vector(2)" : "")}});
                insert into kinds values (
                    -128, 255, -2, 8388607, -2147483648, 4294967295, 9007199254740993, 18446744073709551615,
                    1.50, 12345678901234567890123456789012345.123456789012345678901234567890, 0.5, 0.1, 18446744073709551615, 2026,
                    '2026-01-22', '0000-00-00', '2026-01-22 15:19:01.785309', '0000-00-00 00:00:00', '2026-01-22 15:19:01.1',
                    '-838:59:59', '838:59:58.999999', '15:19:01',
                    'ab', 'жълт', 'text', 'b', 'x,y', 0x0A1B, x'', 0xFF, '{"a": 1}', ST_GeomFromText('POINT(1 2)'), null
                    {{(maria ? ", '6f9619ff-8b86-d011-b42d-00c04fd430c8', '1.2.3.4', '::1', VEC_FromText('[1,2.5]')" : "")}});
                select * from kinds
                """;

            var run = await tab.RunAsync(script);

            Assert.Equal("Completed", Status(run));
            var fields = run.Batches[0].GetProperty("fields").EnumerateArray().ToArray();
            Assert.Equal(
                ["tinyint", "tinyint unsigned", "smallint", "mediumint", "int", "int unsigned", "bigint", "bigint unsigned",
                 "decimal", "decimal", "float", "double", "bit", "year",
                 "date", "date", "datetime", "datetime", "timestamp", "time", "time", "time",
                 "char", "varchar", "text", "enum", "set", "binary", "varbinary", "blob",
                 maria ? "text" : "json", "geometry", "int", .. (maria ? (string[])["char", "char", "char", "varbinary"] : [])],
                fields.Select(field => field.GetProperty("dataTypeName").GetString()));
            Assert.Equal(
                ["Number", "Number", "Number", "Number", "Number", "Number", "Number", "Number",
                 "Number", "Number", "Number", "Number", "Number", "Number",
                 "DateTime", "DateTime", "DateTime", "DateTime", "DateTime", "DateTime", "DateTime", "DateTime",
                 "Text", "Text", "Text", "Text", "Text", "Binary", "Binary", "Binary",
                 // MariaDB sends json as longtext: nothing tells them apart.
                 maria ? "Text" : "Json", "Binary", "Number", .. (maria ? (string[])["Text", "Text", "Text", "Binary"] : [])],
                fields.Select(field => field.GetProperty("category").GetString()));
            var row = Assert.Single(Rows(run)).Select(Text).ToArray();
            Assert.Equal(
                ["-128", "255", "-2", "8388607", "-2147483648", "4294967295", "\"9007199254740993\"", "\"18446744073709551615\"",
                 "\"1.50\"", "\"12345678901234567890123456789012345.123456789012345678901234567890\"", "0.5", "0.1", "\"18446744073709551615\"", "2026",
                 "\"2026-01-22\"", "\"0000-00-00\"", "\"2026-01-22 15:19:01.785309\"", "\"0000-00-00 00:00:00\"", "\"2026-01-22 15:19:01.1\"",
                 "\"-838:59:59\"", "\"838:59:58.999999\"", "\"15:19:01\"",
                 "\"ab\"", "\"жълт\"", "\"text\"", "\"b\"", "\"x,y\"", "\"0x0A1B\"", "\"0x\"", "\"0xFF\"", "\"{\\\"a\\\": 1}\"",
                 "\"0x000000000101000000000000000000F03F0000000000000040\"", "null",
                 .. (maria ? (string[])["\"6f9619ff-8b86-d011-b42d-00c04fd430c8\"", "\"1.2.3.4\"", "\"::1\"", "\"0x0000803F00002040\""] : [])],
                row);
        }

        [Fact]
        public async Task DELIMITER_lets_a_script_make_and_call_a_procedure()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await RootAsync();

            var run = await tab.RunAsync("delimiter $$\ncreate procedure p_delim() begin select 1 as a; select 2 as b; end$$\ndelimiter ;\ncall p_delim();\ndrop procedure p_delim");

            Assert.Equal("Completed", Status(run));
            Assert.Equal(3, run.Statements.Count);
            Assert.Equal([2, 4, 5], run.Statements.Select(statement => statement.GetProperty("line").GetInt32()));
            Assert.Equal(["a", "b"], run.Batches.Select(batch => batch.GetProperty("fields")[0].GetProperty("fieldName").GetString()));
            Assert.Equal(0, await _fixture.ScalarAsync($"select count(*) from information_schema.routines where routine_schema = '{MySqlServerFixture.RunDatabase}' and routine_name = 'p_delim'"));
        }

        [Fact]
        public async Task Without_DELIMITER_a_procedure_is_cut_at_its_first_semicolon_and_the_server_says_so()
        {
            await using var tab = await RootAsync(MySqlServerFixture.Database);

            var run = await tab.RunAsync("create procedure p_cut() begin select 1; end");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Statement 1 of 2 (line 1): Error 1064 (42000): You have an error in your SQL syntax", Error(run));
            Assert.EndsWith(MySqlErrorDescriber.DelimiterHint, Error(run));
            // Where the first semicolon is: the server's input ended there.
            Assert.Equal("create procedure p_cut() begin select 1".Length, run.Finished.GetProperty("errorOffset").GetInt32());
            Assert.Single(run.Statements);
        }

        [Fact]
        public async Task A_bad_DELIMITER_line_is_refused_before_the_statement_above_it_runs()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var run = await tab.RunAsync("insert into written values (201);\ndelimiter\nselect 1");

            Assert.Equal("Failed", Status(run));
            Assert.Equal("DELIMITER without a separator (line 2): write it like DELIMITER $$.", Error(run));
            Assert.Empty(run.Statements);
            Assert.Equal(0, await WrittenAsync(201));
        }

        [Fact]
        public async Task A_failing_statement_names_itself_and_the_statements_after_it_do_not_run()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var run = await tab.RunAsync("select 1;\n\nselect * from nope;\nselect 4");

            Assert.Equal("Failed", Status(run));
            Assert.Equal("Statement 2 of 3 (line 3): Error 1146 (42S02): Table 'run_tests.nope' doesn't exist", Error(run));
            Assert.Equal(JsonValueKind.Null, run.Finished.GetProperty("errorOffset").ValueKind);
            Assert.Equal(2, run.Statements.Count);
        }

        [Fact]
        public async Task A_procedure_that_fails_after_some_rows_shows_the_rows_and_then_the_error()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var run = await tab.RunAsync("call rows_then_error()");

            Assert.Equal("Failed", Status(run));
            Assert.Equal(2, Rows(run).Count);
            Assert.Contains("after the rows", Error(run));
        }

        [Fact]
        public async Task Each_statement_commits_on_its_own()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var run = await tab.RunAsync("insert into written values (202);\nselect * from nope");

            Assert.Equal("Failed", Status(run));
            Assert.Equal(1, await WrittenAsync(202));
        }

        [Theory]
        [InlineData("start transaction; insert into written values (203)")]
        [InlineData("set autocommit = 0; insert into written values (203)")]
        [InlineData("start transaction; insert into written values (203); select * from nope")]
        public async Task A_transaction_left_open_is_rolled_back(string script)
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            // The session's number first, to ask the server about its transaction.
            var run = await tab.RunAsync("select connection_id();\n" + script);

            // Directly after the run: its transaction is gone by then, not only uncommitted.
            Assert.Equal(0, await _fixture.OpenTransactionsAsync(Number(Rows(run)[0][0])));
            Assert.Equal(0, await WrittenAsync(203));
            // The next run sees what was committed before and nothing of it.
            var next = await tab.RunAsync("select count(*) from written where id = 203");
            Assert.Equal(0, Number(Assert.Single(Rows(next))[0]));
        }

        [Fact]
        public async Task A_transaction_left_open_by_a_stopped_run_is_rolled_back()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();
            var executionId = await tab.StartAsync("start transaction; insert into written values (204); select sleep(30)");
            await Task.Delay(TimeSpan.FromSeconds(1));
            // The statement that is running is the only one with this text, and it is the run's session.
            var sessionId = await _fixture.ScalarAsync("select id from information_schema.PROCESSLIST where info = 'select sleep(30)'");
            Assert.NotEqual(0, sessionId);

            var (finished, _) = await tab.StopAsync(executionId);

            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            Assert.Equal(0, await _fixture.OpenTransactionsAsync(sessionId));
            Assert.Equal(0, await WrittenAsync(204));
        }

        [Fact]
        public async Task CREATE_TABLE_commits_an_open_transaction()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await RootAsync();

            var run = await tab.RunAsync("start transaction; insert into written values (205); create table commits_t (a int); rollback");

            Assert.Equal("Completed", Status(run));
            Assert.Equal(1, await WrittenAsync(205));
        }

        [Fact]
        public async Task Nothing_of_a_run_reaches_the_next_one()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();
            await using var root = await RootAsync();

            var first = await tab.RunAsync("lock tables written write; select get_lock('mdbnav_a', 0); create temporary table tmp_a (a int); set @a = 7; set sql_mode = 'ANSI_QUOTES'");
            var next = await tab.RunAsync("select @a is null, @@sql_mode not like '%ANSI_QUOTES%', is_free_lock('mdbnav_a');\ninsert into written values (206)");
            var temporary = await tab.RunAsync("select count(*) from tmp_a");
            var other = await root.RunAsync("select is_free_lock('mdbnav_a')");

            Assert.Equal("Completed", Status(first));
            Assert.Equal("Completed", Status(next));
            Assert.Equal([1, 1, 1], Assert.Single(Rows(next)).Select(Number));
            Assert.Equal("Failed", Status(temporary));
            Assert.Contains("tmp_a' doesn't exist", Error(temporary));
            Assert.Equal(1, Number(Assert.Single(Rows(other))[0]));
            Assert.Equal(1, await WrittenAsync(206));
        }

        [Fact]
        public async Task A_role_does_not_reach_the_next_run()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await RoleUserAsync();

            var first = await tab.RunAsync("set role run_role; select id from noting limit 1");
            var role = await tab.RunAsync("select current_role()");
            var view = await tab.RunAsync("select id from noting");

            Assert.Equal("Completed", Status(first));
            // None: MySQL says NONE, MariaDB NULL.
            var current = Assert.Single(Rows(role))[0];
            Assert.True(current.ValueKind == JsonValueKind.Null || current.GetString() == "NONE", Text(current));
            Assert.Equal("Failed", Status(view));
            Assert.Contains("denied", Error(view));
        }

        [Fact]
        public async Task A_database_chosen_where_the_driver_cannot_hear_of_it_does_not_reach_the_next_run()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();

            var first = await tab.RunAsync("set session_track_schema = off; use information_schema");
            var next = await tab.RunAsync("select database()");

            Assert.Equal("Completed", Status(first));
            Assert.Equal("\"run_tests\"", Text(Assert.Single(Rows(next))[0]));
        }

        [Theory]
        [InlineData("select sleep(30)")]
        [InlineData("select count(*) from big a, big b, big c where a.id + b.id + c.id = 0")]
        public async Task Stop_ends_a_running_query_and_the_next_run_works(string sql)
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();
            var executionId = await tab.StartAsync(sql);
            await Task.Delay(TimeSpan.FromSeconds(0.5));

            var (finished, took) = await tab.StopAsync(executionId);
            var next = await tab.RunAsync("select count(*) from big");

            // Cancelled, not a result: a stopped SLEEP() returns 1 and fails nothing.
            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            Assert.True(took < TimeSpan.FromSeconds(5), took.ToString());
            Assert.Equal(1000, Number(Assert.Single(Rows(next))[0]));
        }

        // The functions of root have SQL SECURITY DEFINER: while one runs, the server refuses KILL QUERY and KILL of
        // another user's session, and hides the session from its own user. The app tries again until one try lands between two calls.
        // These two leave the session time outside the function. A query that is nearly always inside one, such as
        // select slowf(id) from big with DO SLEEP(0.1), may be given up after 10 seconds: a limit of the servers, so no fact asserts it.
        [Theory]
        [InlineData("select hold(1, 30), sleep(30)")]
        [InlineData("select sum(hold(id, 1)), sum(sleep(0.1)) from big")]
        public async Task Stop_ends_a_query_that_calls_a_function_of_another_owner(string sql)
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();
            var executionId = await tab.StartAsync(sql);
            await Task.Delay(TimeSpan.FromSeconds(0.5));

            var (finished, took) = await tab.StopAsync(executionId);

            // Cancelled without an error shows that nothing was given up: a run that is, ends Failed, and never before 10 seconds.
            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, finished.GetProperty("error").ValueKind);
            Assert.True(took < TimeSpan.FromSeconds(9.5), took.ToString());
            Assert.True(await _fixture.NothingRunsAsync(MySqlServerFixture.WriterUser, TimeSpan.FromSeconds(5)), "The statement is still running in the server.");
        }

        // The procedure handles the error of KILL QUERY itself and goes on. KILL ends the session, and the transaction with it.
        [Fact]
        public async Task Stop_ends_a_procedure_that_goes_on_after_KILL_QUERY()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();
            var executionId = await tab.StartAsync("start transaction; insert into written values (9); call stubborn()");
            await Task.Delay(TimeSpan.FromSeconds(0.5));

            var (finished, took) = await tab.StopAsync(executionId);

            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, finished.GetProperty("error").ValueKind);
            Assert.True(took < TimeSpan.FromSeconds(9.5), took.ToString());
            Assert.True(await _fixture.NothingRunsAsync(MySqlServerFixture.WriterUser, TimeSpan.FromSeconds(5)), "The statement is still running in the server.");
            Assert.Equal(0, await WrittenAsync(9));
        }

        // Nothing can end it: slow() is root's, and run_writer may not kill what runs inside it. After 10 seconds the app gives
        // up and says so; the server goes on until the procedure is over.
        [Fact]
        public async Task A_statement_the_server_does_not_stop_ends_the_run_after_10_seconds_and_says_so()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var tab = await WriterAsync();
            var executionId = await tab.StartAsync("call slow(13)");
            await Task.Delay(TimeSpan.FromSeconds(0.5));

            var (finished, took) = await tab.StopAsync(executionId);

            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.Equal(
                "Stopped.\nThe server didn't stop the statement within 10 seconds, so its connection was given up. "
                + "The server may go on with the statement, and what it changes may stay.",
                finished.GetProperty("error").GetString());
            Assert.InRange(took, GiveUpTime, TimeSpan.FromSeconds(13));
            // The procedure is over after 13 seconds, and the database may only be dropped when nothing runs in it.
            Assert.True(await _fixture.NothingRunsAsync(MySqlServerFixture.WriterUser, TimeSpan.FromSeconds(10)), "The procedure is still running.");
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlQueryTestsOnMySql : MySqlQueryTests
    {
        public MySqlQueryTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlQueryTestsOnMariaDb : MySqlQueryTests
    {
        public MySqlQueryTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
