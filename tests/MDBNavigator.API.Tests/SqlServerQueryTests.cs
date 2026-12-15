using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Running scripts on MS SQL Server; mirrors QueryTests. Each fact signs in a fresh user, connects, and listens on the
    // hub before it starts a query, so no message is missed.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerQueryTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan CancelTimeout = TimeSpan.FromSeconds(15);

        private readonly SqlServerAppFixture _fixture;

        public SqlServerQueryTests(SqlServerAppFixture fixture) => _fixture = fixture;

        private static int ErrorOffset(QueryRun run) => run.Finished.GetProperty("errorOffset").GetInt32();

        [Fact]
        public async Task A_select_streams_its_rows_and_finishes()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select id, name from dbo.smoke_items order by id", hub);

            Assert.Equal("Completed", Status(run));
            Assert.Equal(2, run.Finished.GetProperty("rowCount").GetInt32());
            Assert.Equal(JsonValueKind.Null, run.Finished.GetProperty("error").ValueKind);
            Assert.Equal(JsonValueKind.Null, run.Finished.GetProperty("errorOffset").ValueKind);

            var fields = run.Batches[0].GetProperty("fields").EnumerateArray().ToArray();
            Assert.Equal(["id", "name"], fields.Select(field => field.GetProperty("fieldName").GetString()));
            Assert.Equal(["Number", "Text"], fields.Select(field => field.GetProperty("category").GetString()));
            Assert.Equal(["int", "nvarchar"], fields.Select(field => field.GetProperty("dataTypeName").GetString()));
            Assert.Equal(["[1,\"one\"]", "[2,\"two\"]"], Rows(run).Select(row => row.GetRawText()));
        }

        [Fact]
        public async Task A_script_runs_batch_by_batch()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select 1\nGO\nselect 2", hub);

            Assert.Equal("Completed", Status(run));
            Assert.Equal(2, run.Statements.Count);
            Assert.All(run.Statements, statement => Assert.Equal(2, statement.GetProperty("statementCount").GetInt32()));
            Assert.Equal([1, 3], run.Statements.Select(statement => statement.GetProperty("line").GetInt32()));
            Assert.Equal(2, run.Batches.Select(batch => batch.GetProperty("resultSetIndex").GetInt32()).Distinct().Count());
            Assert.Equal(2, run.Finished.GetProperty("rowCount").GetInt32());
        }

        [Fact]
        public async Task Each_result_set_of_a_batch_comes_on_its_own()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select 1 as a; select 2 as b, 3 as c\nGO\nselect 4 as d", hub);

            Assert.Equal("Completed", Status(run));
            Assert.Equal([0, 1, 2], run.Batches.Select(batch => batch.GetProperty("resultSetIndex").GetInt32()));
            Assert.Equal([0, 0, 1], run.Batches.Select(batch => batch.GetProperty("statementIndex").GetInt32()));
            Assert.Equal(["a", "b,c", "d"], run.Batches.Select(batch =>
                string.Join(",", batch.GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("fieldName").GetString()))));
            Assert.Equal(["[1]", "[2,3]", "[4]"], Rows(run).Select(row => row.GetRawText()));
        }

        [Fact]
        public async Task A_column_without_a_name_is_named_as_in_SSMS()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select 1, 2 as b", hub);

            Assert.Equal(["(No column name)", "b"],
                run.Batches[0].GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("fieldName").GetString()));
        }

        [Fact]
        public async Task Each_type_arrives_in_its_JSON_form()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            const string sql = """
                select cast(1 as tinyint) ti, cast(-2 as smallint) si, 3 i, cast(9007199254740993 as bigint) bi,
                    cast(1.50 as decimal(10, 2)) d, cast(12345678901234567890123456789012.123456 as decimal(38, 6)) dbig,
                    cast(12.34 as money) m, cast(2171.2942 as money) m2, cast(-1.5 as smallmoney) sm,
                    cast(0.5 as real) r, cast(0.1 as float) f, cast(1 as bit) b,
                    cast('2026-01-22' as date) dt, cast('15:19:01.7853' as time) t, cast('15:19:01' as time(0)) t0,
                    cast('2026-01-22 15:19:01.787' as datetime) dtm, cast('2026-01-22 15:19:01.7853' as datetime2) dt2,
                    cast('2026-01-22 15:19:00' as smalldatetime) sdt, cast('2026-01-22 15:19:01.785 +01:00' as datetimeoffset) dto,
                    cast('6f9619ff-8b86-d011-b42d-00c04fd430c8' as uniqueidentifier) g, cast('ab' as char(4)) c, N'жълт' nv,
                    cast('<a/>' as xml) x, 0x0A1B bin, cast(0x as varbinary(max)) em, hierarchyid::Parse('/1/2/') h,
                    cast(cast('2026-01-22' as date) as sql_variant) vd, cast(cast(5 as bigint) as sql_variant) vbi,
                    cast(N'x' as sql_variant) vs, cast(null as int) n
                """;

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub);

            Assert.Equal("Completed", Status(run));
            var fields = run.Batches[0].GetProperty("fields").EnumerateArray().ToArray();
            Assert.Equal(
                ["tinyint", "smallint", "int", "bigint", "decimal", "decimal", "money", "money", "smallmoney", "real", "float", "bit",
                 "date", "time", "time", "datetime", "datetime2", "smalldatetime", "datetimeoffset", "uniqueidentifier", "char",
                 "nvarchar", "xml", "varbinary", "varbinary", "hierarchyid", "sql_variant", "sql_variant", "sql_variant", "int"],
                fields.Select(field => field.GetProperty("dataTypeName").GetString()));
            Assert.Equal(
                ["Number", "Number", "Number", "Number", "Number", "Number", "Number", "Number", "Number", "Number", "Number", "Boolean",
                 "DateTime", "DateTime", "DateTime", "DateTime", "DateTime", "DateTime", "DateTime", "Other", "Text",
                 "Text", "Text", "Binary", "Binary", "Binary", "Other", "Other", "Other", "Number"],
                fields.Select(field => field.GetProperty("category").GetString()));
            var row = Assert.Single(Rows(run)).EnumerateArray().Select(Text);
            Assert.Equal(
                ["1", "-2", "3", "\"9007199254740993\"", "\"1.50\"", "\"12345678901234567890123456789012.123456\"",
                 "\"12.34\"", "\"2171.2942\"", "\"-1.50\"", "0.5", "0.1", "true",
                 "\"2026-01-22\"", "\"15:19:01.7853\"", "\"15:19:01\"", "\"2026-01-22 15:19:01.787\"", "\"2026-01-22 15:19:01.7853\"",
                 "\"2026-01-22 15:19:00\"", "\"2026-01-22 15:19:01.785 +01:00\"", "\"6F9619FF-8B86-D011-B42D-00C04FD430C8\"", "\"ab  \"",
                 "\"жълт\"", "\"<a />\"", "\"0x0A1B\"", "\"0x\"", "\"0x5B40\"", "\"2026-01-22 00:00:00\"", "\"5\"", "\"x\"", "null"],
                row);
        }

        [Fact]
        public async Task A_failing_batch_reports_its_error_in_the_SSMS_style()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select * from no_such_table", hub);

            Assert.Equal("Failed", Status(run));
            Assert.Equal("Msg 208, Level 16, State 1: Invalid object name 'no_such_table'.", Error(run));
            Assert.Equal(0, ErrorOffset(run));
        }

        [Fact]
        public async Task A_failing_batch_in_a_script_is_named_and_stops_the_script()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select 1\nGO\nselect * from no_such_table\nGO\nselect 3", hub);

            Assert.Equal("Failed", Status(run));
            Assert.Equal("Statement 2 of 3 (line 3): Msg 208, Level 16, State 1: Invalid object name 'no_such_table'.", Error(run));
            // The third batch never started.
            Assert.Equal(2, run.Statements.Count);
        }

        // Spec decision 16: SQL Server decides what an error does inside a batch. A division by zero ends only its
        // statement, so the batch goes on and its later result sets arrive; the run then fails after the batch.
        [Fact]
        public async Task An_error_that_ends_only_its_statement_fails_the_run_after_the_batch()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select 1 as a; select 1/0 as z; select 2 as b\nGO\nselect 3 as c", hub);

            Assert.Equal("Failed", Status(run));
            Assert.Equal("Statement 1 of 2 (line 1): Msg 8134, Level 16, State 1: Divide by zero error encountered.", Error(run));
            Assert.Equal(["a", "z", "b"], run.Batches.Select(batch => batch.GetProperty("fields")[0].GetProperty("fieldName").GetString()));
            Assert.Single(run.Statements);
            Assert.Empty(run.StatementResults!);
        }

        [Fact]
        public async Task Several_errors_of_a_batch_come_one_per_line()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select 1/0; select * from no_such_table", hub);

            Assert.Equal("Failed", Status(run));
            Assert.Equal(
                "Msg 8134, Level 16, State 1: Divide by zero error encountered.\nMsg 208, Level 16, State 1: Invalid object name 'no_such_table'.",
                Error(run));
        }

        // SqlClient sends errors up to class 16 as events but throws one of class 17 to 19: the batch is not read further,
        // and the error comes after those before it.
        [Fact]
        public async Task An_error_SqlClient_throws_ends_the_batch_after_the_errors_before_it()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId,
                "select 1 as a; select 1/0 as z; raiserror('boom17', 17, 1); select 2 as b\nGO\nselect 3 as c", hub);

            Assert.Equal("Failed", Status(run));
            Assert.Equal(
                "Statement 1 of 2 (line 1): Msg 8134, Level 16, State 1: Divide by zero error encountered.\nMsg 50000, Level 17, State 1: boom17",
                Error(run));
            Assert.Equal(["a", "z"], run.Batches.Select(batch => batch.GetProperty("fields")[0].GetProperty("fieldName").GetString()));
            Assert.Single(run.Statements);
        }

        [Fact]
        public async Task Errors_beyond_the_limit_are_replaced_by_one_line_saying_how_many()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId,
                "declare @i int = 0; while @i < 150 begin raiserror('again', 16, 1); set @i += 1; end", hub);

            Assert.Equal("Failed", Status(run));
            var lines = Error(run)!.Split('\n');
            Assert.Equal(101, lines.Length);
            Assert.All(lines[..100], line => Assert.Equal("Msg 50000, Level 16, State 1: again", line));
            Assert.Equal("50 more errors were not shown.", lines[100]);
        }

        [Fact]
        public async Task GO_with_a_count_is_refused_before_anything_runs()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select 1\nGO\nselect 2\nGO 3", hub);

            Assert.Equal("Failed", Status(run));
            Assert.Equal("GO with a count isn't supported (line 4): each batch runs once. Repeat the batch, or loop with WHILE.", Error(run));
            Assert.Empty(run.Statements);
            Assert.Empty(run.Batches);
        }

        [Fact]
        public async Task A_running_query_can_be_cancelled()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var executionId = Guid.NewGuid().ToString();
            await SqlServerAppFixture.EnsureListeningAsync(session, connectionId, hub);
            await SqlServerAppFixture.PostExecuteAsync(session, connectionId, "waitfor delay '00:00:30'", executionId).ShouldBeAsync(HttpStatusCode.Accepted);
            await hub.WaitForStatementStartedAsync(executionId, Timeout);

            await session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);

            var finished = await hub.WaitForFinishedAsync(executionId, CancelTimeout);
            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
        }

        [Fact]
        public async Task Statements_that_change_data_are_applied()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var table = $"dbo.smoke_tmp_{Guid.NewGuid():N}";

            var create = await SqlServerAppFixture.RunAsync(session, connectionId, $"create table {table} (id int)\nGO\ninsert into {table} values (1), (2), (3)", hub);
            var count = await SqlServerAppFixture.RunAsync(session, connectionId, $"select count(*) as n, count_big(*) as big from {table}", hub);
            var drop = await SqlServerAppFixture.RunAsync(session, connectionId, $"drop table {table}", hub);

            Assert.Equal("Completed", Status(create));
            Assert.Equal(3, create.Finished.GetProperty("recordsAffected").GetInt32());
            Assert.Equal("Completed", Status(count));
            Assert.Equal("Completed", Status(drop));
            // count(*) is an int in SQL Server; count_big(*) a bigint, which goes out as a string (SqlServerCellValue).
            Assert.Equal(["[3,\"3\"]"], Rows(count).Select(row => row.GetRawText()));
        }

        [Fact]
        public async Task A_transaction_can_span_batches()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var table = $"dbo.smoke_tx_{Guid.NewGuid():N}";

            var run = await SqlServerAppFixture.RunAsync(session, connectionId,
                $"create table {table} (id int)\nGO\nbegin transaction\nGO\ninsert into {table} values (1)\nGO\ncommit\nGO\nselect count(*) from {table}\nGO\ndrop table {table}", hub);

            Assert.Equal("Completed", Status(run));
            Assert.Equal(["[1]"], Rows(run).Select(row => row.GetRawText()));
        }

        // The pool keeps a closed connection, open transaction and locks included, until it is used again; the run rolls
        // the transaction back itself. The check runs in another database, so it gets a connection from another pool.
        [Fact]
        public async Task A_transaction_left_open_is_rolled_back_when_the_run_ends()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var table = $"smoke_open_{Guid.NewGuid():N}";

            await SqlServerAppFixture.RunAsync(session, connectionId, $"create table dbo.{table} (id int)", hub);
            var open = await SqlServerAppFixture.RunAsync(session, connectionId, $"begin transaction; insert into dbo.{table} values (1);", hub);
            var check = await SqlServerAppFixture.RunAsync(session, connectionId,
                $"set lock_timeout 2000; select count(*) from smoke.dbo.{table}", hub, database: "master");
            await SqlServerAppFixture.RunAsync(session, connectionId, $"drop table dbo.{table}", hub);

            Assert.Equal("Completed", Status(open));
            Assert.Equal("Completed", Status(check));
            Assert.Equal(["[0]"], Rows(check).Select(row => row.GetRawText()));
        }

        // With these on, SQL Server answers a ROLLBACK with success and doesn't run it.
        [Theory]
        [InlineData("noexec")]
        [InlineData("fmtonly")]
        public async Task A_transaction_left_open_by_a_run_that_turned_running_off_is_rolled_back(string option)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var table = $"smoke_{option}_{Guid.NewGuid():N}";

            await SqlServerAppFixture.RunAsync(session, connectionId, $"create table dbo.{table} (id int)", hub);
            await SqlServerAppFixture.RunAsync(session, connectionId, $"begin transaction; insert into dbo.{table} values (1); set {option} on", hub);
            var check = await SqlServerAppFixture.RunAsync(session, connectionId,
                $"set lock_timeout 2000; select count(*) from smoke.dbo.{table}", hub, database: "master");
            await SqlServerAppFixture.RunAsync(session, connectionId, $"drop table dbo.{table}", hub);

            Assert.Equal("Completed", Status(check));
            Assert.Equal(["[0]"], Rows(check).Select(row => row.GetRawText()));
        }

        // Other changes of the session that the run's rollback can't undo, or that the pool's reset can't: PARSEONLY hides the
        // rollback, SHOWPLAN can't be switched off next to it, and the pool fails on a session that is impersonating
        // someone ("the session is in the kill state"). The run closes such a connection instead of pooling it.
        [Theory]
        [InlineData("set parseonly on")]
        [InlineData("set showplan_xml on")]
        [InlineData("set showplan_text on")]
        [InlineData("execute as login = 'schema_limited'")]
        [InlineData("setuser 'schema_limited'")]
        public async Task A_session_left_changed_by_a_run_is_closed_and_its_transaction_rolled_back(string change)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var table = $"smoke_changed_{Guid.NewGuid():N}";

            await SqlServerAppFixture.RunAsync(session, connectionId, $"create table dbo.{table} (id int)", hub);
            var changed = await SqlServerAppFixture.RunAsync(session, connectionId, $"begin transaction; insert dbo.{table} values (1)\nGO\n{change}", hub);
            // Another database, so another connection: it waits for a lock the changed connection still held.
            var check = await SqlServerAppFixture.RunAsync(session, connectionId,
                $"set lock_timeout 2000; select count(*) from smoke.dbo.{table}", hub, database: "master");
            // The same pool as the changed run: it must get a working connection.
            var next = await SqlServerAppFixture.RunAsync(session, connectionId, "select suser_sname()", hub);
            await SqlServerAppFixture.RunAsync(session, connectionId, $"drop table dbo.{table}", hub);

            Assert.Equal("Completed", Status(changed));
            Assert.Equal("Completed", Status(check));
            Assert.Equal(["[0]"], Rows(check).Select(row => row.GetRawText()));
            Assert.Equal("Completed", Status(next));
            Assert.Equal(["[\"sa\"]"], Rows(next).Select(row => row.GetRawText()));
        }

        // A contained database's user has no login, so SUSER_SID(ORIGINAL_LOGIN()) is NULL for it: a check by SID would take
        // every one of its sessions for an impersonated one and close it after each run. Its connection stays in the pool.
        [Fact]
        public async Task The_connection_of_a_contained_database_user_goes_back_to_the_pool()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            const string database = "smoke_contained";
            const string user = "contained_user";
            const string password = "Contained-pw-1";

            await SqlServerAppFixture.RunAsync(session, connectionId,
                $"exec sp_configure 'contained database authentication', 1; reconfigure; create database {database} containment = partial", hub, "master");
            try
            {
                await SqlServerAppFixture.RunAsync(session, connectionId,
                    $"create user {user} with password = '{password}'; alter role db_owner add member {user}", hub, database);
                var userConnectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(user, password, database));

                var run = await SqlServerAppFixture.RunAsync(session, userConnectionId, "select suser_sname()", hub, database);
                var sessions = await SqlServerAppFixture.RunAsync(session, connectionId,
                    $"select count(*) from sys.dm_exec_sessions where login_name = '{user}'", hub, "master");

                Assert.Equal("Completed", Status(run));
                Assert.Equal([$"[\"{user}\"]"], Rows(run).Select(row => row.GetRawText()));
                // The pool still holds the connection of the run.
                Assert.NotEqual(["[0]"], Rows(sessions).Select(row => row.GetRawText()));
            }
            finally
            {
                await SqlServerAppFixture.RunAsync(session, connectionId,
                    $"alter database {database} set single_user with rollback immediate; drop database {database}", hub, "master");
            }
        }

        // The pool gives the next run the same connection, and its reset keeps the isolation level.
        [Theory]
        [InlineData("select 1")]
        [InlineData("select 1 / 0")]
        [InlineData("waitfor delay '00:00:40'")]
        public async Task The_isolation_level_of_a_run_does_not_reach_the_next_one(string rest)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            await SqlServerAppFixture.EnsureListeningAsync(session, connectionId, hub);
            var executionId = Guid.NewGuid().ToString();

            await SqlServerAppFixture.PostExecuteAsync(session, connectionId,
                $"set transaction isolation level serializable; {rest}", executionId).ShouldBeAsync(HttpStatusCode.Accepted);
            if (rest.StartsWith("waitfor"))
            {
                await hub.WaitForStatementStartedAsync(executionId, Timeout);
                await Task.Delay(TimeSpan.FromSeconds(1));
                await session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
            }
            await hub.WaitForFinishedAsync(executionId, CancelTimeout);
            var level = await SqlServerAppFixture.RunAsync(session, connectionId,
                "select transaction_isolation_level from sys.dm_exec_sessions where session_id = @@spid", hub);

            // 2: READ COMMITTED.
            Assert.Equal(["[2]"], Rows(level).Select(row => row.GetRawText()));
        }

        // See SqlServerQueryRunner.StopOnCancel. At once: Stop comes while the batch is still being sent.
        [Theory]
        [InlineData(1000)]
        [InlineData(0)]
        public async Task Stop_ends_an_endless_loop(int afterMs)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            await SqlServerAppFixture.EnsureListeningAsync(session, connectionId, hub);
            var executionId = Guid.NewGuid().ToString();
            await SqlServerAppFixture.PostExecuteAsync(session, connectionId,
                "declare @x float = 1; while 1 = 1 set @x = sqrt(@x) + 1", executionId).ShouldBeAsync(HttpStatusCode.Accepted);
            await hub.WaitForStatementStartedAsync(executionId, Timeout);
            await Task.Delay(afterMs);

            await session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
            var finished = await hub.WaitForFinishedAsync(executionId, CancelTimeout);

            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
        }

        // After Stop the batch's transaction is still open (checked): the run rolls it back all the same.
        [Fact]
        public async Task A_transaction_left_open_by_a_stopped_run_is_rolled_back()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var table = $"smoke_stop_{Guid.NewGuid():N}";
            await SqlServerAppFixture.RunAsync(session, connectionId, $"create table dbo.{table} (id int)", hub);
            var executionId = Guid.NewGuid().ToString();
            await SqlServerAppFixture.PostExecuteAsync(session, connectionId,
                $"begin transaction; insert into dbo.{table} values (1); waitfor delay '00:00:30'", executionId).ShouldBeAsync(HttpStatusCode.Accepted);
            await hub.WaitForStatementStartedAsync(executionId, Timeout);
            // The insert comes before the wait; give it a moment to be done.
            await Task.Delay(TimeSpan.FromSeconds(1));

            await session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
            var finished = await hub.WaitForFinishedAsync(executionId, CancelTimeout);
            var check = await SqlServerAppFixture.RunAsync(session, connectionId,
                $"set lock_timeout 2000; select count(*) from smoke.dbo.{table}", hub, database: "master");
            await SqlServerAppFixture.RunAsync(session, connectionId, $"drop table dbo.{table}", hub);

            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            Assert.Equal("Completed", Status(check));
            Assert.Equal(["[0]"], Rows(check).Select(row => row.GetRawText()));
        }

        [Fact]
        public async Task A_transaction_left_open_by_a_failing_batch_is_rolled_back()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var table = $"smoke_fail_{Guid.NewGuid():N}";

            await SqlServerAppFixture.RunAsync(session, connectionId, $"create table dbo.{table} (id int)", hub);
            var failed = await SqlServerAppFixture.RunAsync(session, connectionId,
                $"begin transaction; insert into dbo.{table} values (1); select * from no_such_table", hub);
            var check = await SqlServerAppFixture.RunAsync(session, connectionId,
                $"set lock_timeout 2000; select count(*) from smoke.dbo.{table}", hub, database: "master");
            await SqlServerAppFixture.RunAsync(session, connectionId, $"drop table dbo.{table}", hub);

            Assert.Equal("Failed", Status(failed));
            Assert.Equal("Completed", Status(check));
            Assert.Equal(["[0]"], Rows(check).Select(row => row.GetRawText()));
        }

        // SQL Server reports a line, not a character: the place is the first character on it that isn't blank.
        [Fact]
        public async Task An_error_says_where_it_is()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            const string sql = "select 1 as a\n    select nosuch from dbo.smoke_items";

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub);

            Assert.Equal("Failed", Status(run));
            Assert.Equal("Msg 207, Level 16, State 1: Invalid column name 'nosuch'.", Error(run));
            Assert.Equal(sql.IndexOf("select nosuch", StringComparison.Ordinal), ErrorOffset(run));
        }

        // A batch's lines count from its text, the comment before its first word included (checked); the offset counts
        // from the start of the script.
        [Fact]
        public async Task The_place_counts_from_the_start_of_the_script()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            const string sql = "select 1\nGO\n-- second\nselect * from no_such_table";

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub);

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Statement 2 of 2 (line 4): ", Error(run));
            Assert.Equal(sql.IndexOf("select * from", StringComparison.Ordinal), ErrorOffset(run));
        }

        [Fact]
        public async Task The_place_follows_Windows_line_ends()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            const string sql = "select 1 as a\r\nselect 2 as b\r\nselect * from no_such_table";

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub);

            Assert.Equal(sql.IndexOf("select * from", StringComparison.Ordinal), ErrorOffset(run));
        }

        // Unlike PostgreSQL, SQL Server names a line for an error found while the statement ran: the line where the
        // statement starts.
        [Fact]
        public async Task A_runtime_error_is_placed_where_its_statement_starts()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            const string sql = "select 1 as a;\nselect\n  1/0 as z";

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub);

            Assert.Equal("Msg 8134, Level 16, State 1: Divide by zero error encountered.", Error(run));
            Assert.Equal(sql.IndexOf("select\n", StringComparison.Ordinal), ErrorOffset(run));
        }

        // The procedure line takes the place of PostgreSQL's QUERY and CONTEXT; its line counts in the procedure's text,
        // so there is no place in the user's.
        [Fact]
        public async Task An_error_inside_a_procedure_names_it_and_has_no_place()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var procedure = $"dbo.smoke_fails_{Guid.NewGuid():N}";

            var create = await SqlServerAppFixture.RunAsync(session, connectionId, $"create procedure {procedure} as\nselect 1 as a;\nselect 1/0 as z", hub);
            var run = await SqlServerAppFixture.RunAsync(session, connectionId, $"exec {procedure}", hub);
            var drop = await SqlServerAppFixture.RunAsync(session, connectionId, $"drop procedure {procedure}", hub);

            Assert.Equal("Completed", Status(create));
            Assert.Equal("Failed", Status(run));
            Assert.Equal($"Msg 8134, Level 16, State 1: Divide by zero error encountered.\nProcedure: {procedure}, line 3", Error(run));
            Assert.Equal(JsonValueKind.Null, run.Finished.GetProperty("errorOffset").ValueKind);
            Assert.Equal("Completed", Status(drop));
        }

        // The procedure a batch creates is the batch's own text: SQL Server names it bare and counts its lines in the batch.
        [Fact]
        public async Task An_error_in_a_procedure_being_created_has_its_place()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var name = $"smoke_bad_{Guid.NewGuid():N}";
            var sql = $"-- a new procedure\ncreate procedure dbo.{name} as\nselect 1 as a\nselect from where";

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub);

            Assert.Equal("Failed", Status(run));
            Assert.Equal($"Msg 156, Level 15, State 1: Incorrect syntax near the keyword 'from'.\nProcedure: {name}, line 4", Error(run));
            Assert.Equal(sql.IndexOf("select from", StringComparison.Ordinal), ErrorOffset(run));
        }

        // SQL Server's "The statement has been terminated." follows the error that ended the statement, as in SSMS: part of
        // the error, not a message. (The insert fails, so dbo.smoke_items doesn't change.)
        [Fact]
        public async Task A_statement_the_server_ended_is_followed_by_the_line_that_says_so()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "insert into dbo.smoke_items (id, name) values (1, N'again')", hub);

            Assert.Equal("Failed", Status(run));
            var lines = Error(run)!.Split('\n');
            Assert.Equal(2, lines.Length);
            Assert.StartsWith("Msg 2627, Level 14, State 1: Violation of PRIMARY KEY constraint ", lines[0]);
            Assert.Equal("The statement has been terminated.", lines[1]);
            Assert.Empty(run.Notices!);
        }

        [Fact]
        public async Task A_permission_error_reads_as_in_SSMS()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session,
                _fixture.ConnectBody(SqlServerAppFixture.LimitedUser, SqlServerAppFixture.LimitedPassword));
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select * from dbo.smoke_items", hub);

            Assert.Equal("Failed", Status(run));
            Assert.Equal("Msg 229, Level 14, State 5: The SELECT permission was denied on the object 'smoke_items', database 'smoke', schema 'dbo'.", Error(run));
            Assert.Equal(0, ErrorOffset(run));
        }

        // SQL Server counts an error in dynamic SQL in the string: line 3 here, which in the batch starts inside the
        // string. No mark rather than a wrong one.
        [Fact]
        public async Task An_error_in_dynamic_SQL_isnt_marked_inside_its_string()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            var run = await SqlServerAppFixture.RunAsync(session, connectionId, "select 1 as a\nexec ('select 1 as b\nselect 2 as c\nselect nosuch')", hub);

            Assert.Equal("Failed", Status(run));
            Assert.Equal("Msg 207, Level 16, State 1: Invalid column name 'nosuch'.", Error(run));
            Assert.Equal(JsonValueKind.Null, run.Finished.GetProperty("errorOffset").ValueKind);
        }

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        private static List<JsonElement> Rows(QueryRun run) => run.Batches
            .SelectMany(batch => batch.GetProperty("rows").EnumerateArray())
            .ToList();

        // A cell as JSON text, with strings unescaped, so the expected values read as the user sees them.
        private static string Text(JsonElement cell) => cell.ValueKind == JsonValueKind.String
            ? "\"" + cell.GetString() + "\""
            : cell.GetRawText();
    }
}
