using MDBNavigator.API.Tests.Infrastructure;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Xml.Linq;

namespace MDBNavigator.API.Tests
{
    // The plan option of a run on MS SQL Server: SHOWPLAN_XML (Estimate), which must never run anything, and STATISTICS XML
    // (Analyze), which runs the batch and must undo it; mirrors PlanTests. The class has a database of its own, put back
    // before each test. Every row of "marks" was put there by something that ran: "seed" by the setup, anything else by a
    // plan that shouldn't have.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerPlanTests : IClassFixture<SqlServerPlanTests.PlanDatabase>, IAsyncLifetime
    {
        private const string PlanDb = "plans";
        // What the user reads when changes stayed, or may have.
        private const string Permanent = "A trigger committed the transaction, so Explain Analyze could not undo the changes made before that: they are permanent.";
        private const string RolledBackInside = "A trigger ended the transaction with ROLLBACK. What the trigger did after its ROLLBACK may be permanent.";
        private const string EndedEarly = "The transaction ended before the batch did. If a trigger ended it with ROLLBACK, what the trigger did after that may be permanent.";
        private const string NotConfirmed = "Couldn't confirm that the changes were undone. SQL Server undoes them when the connection closes, which can take a while, unless a trigger committed them.";

        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        private readonly SqlServerAppFixture _fixture;
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _connectionId = "";

        public SqlServerPlanTests(SqlServerAppFixture fixture) => _fixture = fixture;

        public async Task InitializeAsync()
        {
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _connectionId = await _fixture.ConnectAsync(_session);
            _hub = await _session.ListenAsync();
            await SetupAsync("""
                truncate table marks; insert marks (what) values ('seed');
                delete commits; delete rolls_back; delete rolls_back_then_commits; delete rolls_back_then_writes; delete commits_all;
                alter sequence numbers restart;
                """);
        }

        public async Task DisposeAsync()
        {
            await _hub.DisposeAsync();
            _session.Dispose();
        }

        public sealed class PlanDatabase(SqlServerAppFixture fixture) : IAsyncLifetime
        {
            public async Task InitializeAsync()
            {
                await RunSetupAsync($"create database {PlanDb}", SqlServerAppFixture.Database);
                await RunSetupAsync("""
                    create table dbo.marks (id int identity primary key, what varchar(50) not null);
                    create table dbo.items (id int not null primary key, name nvarchar(50) not null);
                    insert dbo.items select value, concat(N'item ', value) from generate_series(1, 1000);
                    create table dbo.commits (id int);
                    create table dbo.rolls_back (id int);
                    create table dbo.rolls_back_then_commits (id int);
                    create table dbo.rolls_back_then_writes (id int);
                    create table dbo.commits_all (id int);
                    create sequence dbo.numbers as int start with 1;
                    GO
                    create trigger dbo.commits_once on dbo.commits after insert as commit;
                    GO
                    create trigger dbo.rolls_back_all on dbo.rolls_back after insert as rollback;
                    GO
                    create trigger dbo.rolls_back_and_commits on dbo.rolls_back_then_commits after insert as
                    begin rollback; insert dbo.marks (what) values ('audit'); commit end;
                    GO
                    create trigger dbo.rolls_back_and_writes on dbo.rolls_back_then_writes after insert as
                    begin rollback; insert dbo.marks (what) values ('audit') end;
                    GO
                    create trigger dbo.commits_every on dbo.commits_all after insert as while @@trancount > 0 commit;
                    GO
                    create procedure dbo.leaves_mark as insert dbo.marks (what) values ('procedure');
                    GO
                    create procedure dbo.find_item @id int as select name from dbo.items where id = @id;
                    GO
                    create user schema_limited for login schema_limited;
                    grant select, insert to schema_limited;
                    """, PlanDb);
            }

            public Task DisposeAsync()
                => RunSetupAsync($"alter database {PlanDb} set single_user with rollback immediate; drop database {PlanDb}", "master");

            private async Task RunSetupAsync(string sql, string database)
            {
                var (session, _, _) = await fixture.App.NewUserAsync();
                using var signedIn = session;
                var connectionId = await fixture.ConnectAsync(session);
                await using var hub = await session.ListenAsync();
                AssertCompleted(await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub, database));
            }
        }

        [Fact]
        public async Task Explain_returns_the_plan_as_one_xml_cell()
        {
            var run = await RunAsync("select * from items where id = 7", "Estimate");

            AssertCompleted(run);
            var batch = Assert.Single(run.Batches);
            Assert.True(batch.GetProperty("isFirstBatch").GetBoolean());
            Assert.True(batch.GetProperty("isLastBatch").GetBoolean());
            var field = Assert.Single(batch.GetProperty("fields").EnumerateArray());
            Assert.Equal("QUERY PLAN", field.GetProperty("fieldName").GetString());
            Assert.Equal("xml", field.GetProperty("dataTypeName").GetString());
            Assert.Equal("Text", field.GetProperty("category").GetString());
            var plan = PlanOf(run);
            Assert.Equal("Clustered Index Seek", Assert.Single(Named(plan, "RelOp")).Attribute("PhysicalOp")!.Value);
            Assert.Empty(Named(plan, "RunTimeInformation"));
            Assert.Equal(1, Assert.Single(run.Statements).GetProperty("statementCount").GetInt32());
            Assert.Empty(run.StatementResults!);
        }

        // Everything that could run, or stop SQL Server from only planning, in one batch.
        [Fact]
        public async Task Explain_runs_nothing()
        {
            var run = await RunAsync("""
                select * from items;
                insert marks (what) values ('insert');
                update marks set what = 'update';
                exec leaves_mark;
                exec ('set showplan_xml off');
                exec ('insert marks (what) values (''dynamic'')');
                set statistics xml on;
                begin transaction; insert marks (what) values ('transaction'); commit;
                begin try insert marks (what) values ('try'); throw 50000, 'x', 1 end try begin catch insert marks (what) values ('catch') end catch;
                while 1 = 1 insert marks (what) values ('loop');
                select next value for numbers;
                select * into copied from items;
                delete items;
                drop table marks;
                shutdown with nowait;
                """, "Estimate");

            AssertCompleted(run);
            Assert.Contains(Named(PlanOf(run), "StmtSimple"), statement => statement.Attribute("StatementType")!.Value == "DELETE");
            await AssertUnchangedAsync();
            Assert.Equal("1", await ScalarAsync("select next value for numbers"));
            Assert.Equal("0", await ScalarAsync("select count(*) from sys.tables where name = 'copied'"));
        }

        [Fact]
        public async Task Explain_of_a_batch_that_turns_planning_off_runs_nothing()
        {
            var run = await RunAsync("insert marks (what) values ('off');\nset showplan_xml off;\ninsert marks (what) values ('off')", "Estimate");

            Assert.Equal("Failed", Status(run));
            Assert.Contains("Msg 1067,", Error(run));
            await AssertUnchangedAsync();
        }

        [Fact]
        public async Task Analyze_returns_what_really_happened_and_none_of_the_rows()
        {
            var run = await RunAsync("declare @max int = 10; select * from items where id <= @max; select count(*) from items", "Analyze");

            AssertCompleted(run);
            Assert.Equal(0, run.Finished.GetProperty("rowCount").GetInt64());
            Assert.Single(run.Batches);
            var plan = PlanOf(run);
            // One document with a plan for each statement, in order.
            Assert.Collection(Named(plan, "StmtSimple").Select(statement => statement.Attribute("StatementText")!.Value),
                text => Assert.Contains("select * from items where id <= @max", text),
                text => Assert.Contains("count", text));
            Assert.Equal("10", Named(plan, "RunTimeCountersPerThread").First().Attribute("ActualRows")!.Value);
        }

        [Fact]
        public async Task Analyze_undoes_the_changes()
        {
            var run = await RunAsync("insert marks (what) values ('analyze'); update items set name = N'x'; delete items; select * into copied from marks", "Analyze");

            AssertCompleted(run);
            Assert.Equal(4, Named(PlanOf(run), "StmtSimple").Count());
            await AssertUnchangedAsync();
            Assert.Equal("item 1", await ScalarAsync("select name from items where id = 1"));
            Assert.Equal("0", await ScalarAsync("select count(*) from sys.tables where name = 'copied'"));
            Assert.Equal("0", await ScalarAsync("select @@trancount"));
        }

        // A trigger can end the transaction; what the batch did before and after it must be undone all the same.
        [Fact]
        public async Task Analyze_undoes_the_changes_also_when_a_trigger_commits()
        {
            var run = await RunAsync("insert marks (what) values ('before'); declare @i int = 0; while @i < 40 begin insert commits values (1); set @i += 1 end; insert marks (what) values ('after')", "Analyze");

            AssertCompleted(run);
            await AssertUnchangedAsync();
            Assert.Equal("0", await ScalarAsync("select count(*) from commits"));
        }

        // After a trigger's ROLLBACK the run can't vouch for what the trigger did next, so it says so, also when the error
        // was caught or the trigger left no error at all. audit: whether the trigger's own row stayed.
        [Theory]
        [InlineData("insert marks (what) values ('before'); insert rolls_back values (1); insert marks (what) values ('after')", true, false)]
        [InlineData("insert marks (what) values ('before'); begin try insert rolls_back values (1) end try begin catch insert marks (what) values ('caught') end catch", false, false)]
        [InlineData("insert marks (what) values ('before'); insert rolls_back_then_commits values (1)", true, true)]
        [InlineData("insert marks (what) values ('before'); insert rolls_back_then_writes values (1); insert marks (what) values ('after')", false, false)]
        public async Task Analyze_says_what_may_have_stayed_when_a_trigger_rolls_back(string sql, bool hasError, bool audit)
        {
            var run = await RunAsync(sql, "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.Equal(hasError, Error(run).StartsWith("Msg 3609,", StringComparison.Ordinal));
            Assert.EndsWith(RolledBackInside, Error(run));
            Assert.Equal(audit ? "seed, audit" : "seed", await ElsewhereAsync("select string_agg(what, ', ') from plans.dbo.marks"));
        }

        // SQL Server rolls back by itself for some errors, and nothing tells that from a trigger's ROLLBACK the batch caught.
        // A batch that can't fire a trigger gets no such sentence.
        [Theory]
        [InlineData("select cast(what as int) from marks", false, false)]
        [InlineData("insert marks (what) values ('x'); select cast(what as int) from marks", true, false)]
        [InlineData("select 1; begin try insert rolls_back_then_commits values (1) end try begin catch select 1 end catch; select 1 / 0", true, true)]
        public async Task Another_error_after_a_rollback_says_what_may_have_stayed(string sql, bool warned, bool audit)
        {
            var run = await RunAsync(sql, "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Msg ", Error(run));
            Assert.Equal(warned, Error(run).EndsWith($"\n{EndedEarly}", StringComparison.Ordinal));
            Assert.Equal(audit ? "seed, audit" : "seed", await ElsewhereAsync("select string_agg(what, ', ') from plans.dbo.marks"));
        }

        [Fact]
        public async Task Stop_after_a_triggers_rollback_says_what_may_have_stayed()
        {
            var finished = await StopAsync("select 1; begin try insert rolls_back_then_commits values (1) end try begin catch select 1 end catch; waitfor delay '00:00:40'",
                "select count(*) from plans.dbo.marks with (nolock) where what = 'audit'");

            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.Equal($"Stopped.\n{EndedEarly}", finished.GetProperty("error").GetString());
            Assert.Equal("seed, audit", await ElsewhereAsync("select string_agg(what, ', ') from plans.dbo.marks"));
        }

        // The one case no guard can stop. It must not look like a clean rollback, whatever comes after it: an error, a caught
        // error, or an option that makes SQL Server run nothing more.
        [Theory]
        [InlineData("insert commits_all values (1)", "Msg 3609,")]
        [InlineData("select 1; begin try insert commits_all values (1) end try begin catch insert marks (what) values ('caught') end catch", "A trigger committed")]
        [InlineData("select 1; begin try insert commits_all values (1) end try begin catch select 1 end catch; set noexec on", "A trigger committed")]
        [InlineData("select 1; begin try insert commits_all values (1) end try begin catch select 1 end catch; set fmtonly on", "A trigger committed")]
        [InlineData("select 1; begin try insert commits_all values (1) end try begin catch select 1 end catch; set statistics profile on", "A trigger committed")]
        public async Task Analyze_says_so_when_a_trigger_made_the_changes_permanent(string sql, string start)
        {
            var run = await RunAsync(sql, "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith(start, Error(run));
            Assert.EndsWith(Permanent, Error(run));
            Assert.Equal("1", await ElsewhereAsync("select count(*) from plans.dbo.commits_all"));
            await AssertUnchangedAsync();
        }

        // STATISTICS PROFILE left on puts a result set of its own before the answer to the rollback.
        [Fact]
        public async Task Analyze_undoes_the_changes_also_when_the_batch_leaves_statistics_profile_on()
        {
            var run = await RunAsync("insert marks (what) values ('profile'); set statistics profile on", "Analyze");

            AssertCompleted(run);
            await AssertUnchangedAsync();
        }

        // The connection dies after the trigger committed everything: nothing can be confirmed, and "SQL Server undoes
        // them" would be false. The message says so.
        [Fact]
        public async Task Analyze_says_so_when_the_connection_dies_after_a_trigger_committed()
        {
            var run = await RunAsync("select 1; begin try insert commits_all values (1) end try begin catch select 1 end catch; raiserror('x', 20, 1) with log", "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.EndsWith(NotConfirmed, Error(run));
            Assert.Equal("1", await ElsewhereAsync("select count(*) from plans.dbo.commits_all"));
        }

        // "Cancelled" alone would hide it.
        [Fact]
        public async Task Analyze_says_so_also_after_Stop()
        {
            var finished = await StopAsync("select 1; begin try insert commits_all values (1) end try begin catch select 1 end catch; waitfor delay '00:00:40'",
                "select count(*) from plans.dbo.commits_all with (nolock)");

            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.Equal($"Stopped.\n{Permanent}", finished.GetProperty("error").GetString());
            Assert.Equal("1", await ElsewhereAsync("select count(*) from plans.dbo.commits_all"));
        }

        [Fact]
        public async Task Analyze_says_so_also_at_the_time_limit()
        {
            var run = await RunLimitedAsync("select 1; begin try insert plans.dbo.commits_all values (1) end try begin catch select 1 end catch; waitfor delay '00:00:40'", "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.Equal($"Stopped after 3 seconds, this server's time limit for one run.\n{Permanent}", Error(run));
            Assert.Equal("1", await ElsewhereAsync("select count(*) from plans.dbo.commits_all"));
        }

        // Without an answer to the rollback the run must not claim one. KILL stands for anything that takes the connection away.
        [Fact]
        public async Task Analyze_does_not_claim_a_rollback_nobody_confirmed()
        {
            var executionId = Guid.NewGuid().ToString();
            await SqlServerAppFixture.PostExecuteAsync(_session, _connectionId, "insert marks (what) values ('killed'); waitfor delay '00:00:40'", executionId, PlanDb, "Analyze")
                .ShouldBeAsync(HttpStatusCode.Accepted);
            await WaitForAsync("select count(*) from plans.dbo.marks with (nolock) where what = 'killed'");

            await ElsewhereAsync("""
                declare @kill nvarchar(50) = (select concat('kill ', request_session_id) from sys.dm_tran_locks
                    where resource_database_id = db_id('plans') and resource_type = 'OBJECT' and resource_associated_entity_id = object_id('plans.dbo.marks'));
                exec (@kill); select 1
                """);

            var finished = await _hub.WaitForFinishedAsync(executionId, Timeout);
            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.EndsWith(NotConfirmed, finished.GetProperty("error").GetString());
            await AssertUnchangedAsync();
        }

        // The catalog of tempdb belongs to everyone on the server.
        [Fact]
        public async Task Analyze_does_not_lock_tempdb()
        {
            var read = "";
            await StopAsync("insert marks (what) values ('running'); waitfor delay '00:00:40'", "select count(*) from plans.dbo.marks with (nolock) where what = 'running'",
                async () => read = await ElsewhereAsync("set lock_timeout 1000; select iif(count(*) >= 0, 'read', '') from tempdb.sys.tables"));

            Assert.Equal("read", read);
            await AssertUnchangedAsync();
        }

        // A level the batch sets must not stop the next plan, or stay for the next run.
        [Fact]
        public async Task The_isolation_level_of_a_batch_does_not_reach_the_next_run()
        {
            await RunAsync("select 1; set transaction isolation level snapshot", "Analyze");
            AssertCompleted(await RunAsync("select * from items where id = 1", "Analyze"));

            await RunAsync("select 1; set transaction isolation level serializable", "Analyze");
            Assert.Equal("2", await ScalarAsync("select transaction_isolation_level from sys.dm_exec_sessions where session_id = @@spid"));
        }

        [Theory]
        [InlineData("insert marks (what) exec leaves_mark", "EXEC")]
        [InlineData("insert marks (what) values ('kept'); commit", "COMMIT")]
        public async Task Analyze_refuses_a_batch_it_may_not_be_able_to_undo(string sql, string word)
        {
            var run = await RunAsync(sql, "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.Contains($"with {word} in it", Error(run));
            Assert.Empty(run.Statements);
            await AssertUnchangedAsync();
        }

        [Fact]
        public async Task A_failing_statement_fails_the_run_at_its_line()
        {
            const string sql = "insert marks (what) values ('before');\n  select 1 / 0;\nselect 2";

            var run = await RunAsync(sql, "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Msg 8134,", Error(run));
            Assert.Equal(sql.IndexOf("select 1", StringComparison.Ordinal), run.Finished.GetProperty("errorOffset").GetInt32());
            Assert.Empty(run.Batches);
            await AssertUnchangedAsync();

            var unknown = await RunAsync("select * from items;\nselect * from nosuch", "Estimate");
            Assert.StartsWith("Msg 208,", Error(unknown));
            Assert.Equal("select * from items;\n".Length, unknown.Finished.GetProperty("errorOffset").GetInt32());
        }

        [Fact]
        public async Task Stop_ends_the_batch_and_undoes_it()
        {
            // Really stopped: not merely called so after the batch has waited to its end.
            var clock = Stopwatch.StartNew();
            var finished = await StopAsync("insert marks (what) values ('stopped'); waitfor delay '00:00:40'",
                "select count(*) from plans.dbo.marks with (nolock) where what = 'stopped'");

            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 20);
            Assert.Equal("1", await ElsewhereAsync("select count(*) from plans.dbo.marks"));
        }

        // The pool puts a session back only when it uses it again; until then a transaction left open would lock others out.
        // So this looks from a run in another database, which takes another connection.
        [Theory]
        [InlineData("insert marks (what) values ('locked')")]
        [InlineData("insert marks (what) values ('locked'); select 1 / 0")]
        [InlineData("insert marks (what) values ('locked'); set noexec on")]
        public async Task Analyze_leaves_no_lock_behind(string sql)
        {
            await RunAsync(sql, "Analyze");

            Assert.Equal("1", await ElsewhereAsync("select count(*) from plans.dbo.marks"));
        }

        // Every run takes a connection from the pool, so an ordinary run after a plan gets the plan's: it must run its
        // script, commit it, and send rows, not plans. Also after the batch switched running off for its session.
        [Theory]
        [InlineData("select * from items", "Estimate")]
        [InlineData("select nosuch from items", "Estimate")]
        [InlineData("select * from items", "Analyze")]
        [InlineData("select 1 / 0", "Analyze")]
        [InlineData("select 1; set noexec on", "Analyze")]
        [InlineData("select 1; set parseonly on", "Estimate")]
        public async Task The_next_run_is_an_ordinary_one(string sql, string plan)
        {
            await RunAsync(sql, plan);

            var run = await RunAsync("insert marks (what) values ('kept')\nGO\nselect what from marks where what = 'kept'");

            AssertCompleted(run);
            Assert.Equal("kept", Assert.Single(run.Batches).GetProperty("rows")[0][0].GetString());
            Assert.Equal("2", await ScalarAsync("select count(*) from marks"));
        }

        [Fact]
        public async Task Without_the_permission_the_server_says_so_and_nothing_is_kept()
        {
            var connectionId = await _fixture.ConnectAsync(_session, _fixture.ConnectBody(SqlServerAppFixture.LimitedUser, SqlServerAppFixture.LimitedPassword, PlanDb));

            foreach (var plan in new[] { "Estimate", "Analyze" })
            {
                var run = await SqlServerAppFixture.RunAsync(_session, connectionId, "insert marks (what) values ('limited'); insert marks (what) values ('limited')", _hub, PlanDb, plan);

                Assert.Equal("Failed", Status(run));
                Assert.Contains($"SHOWPLAN permission denied in database '{PlanDb}'.", Error(run));
            }
            await AssertUnchangedAsync();
        }

        [Fact]
        public async Task A_loop_with_too_many_plans_is_stopped_and_undone()
        {
            var run = await RunAsync("declare @i int = 0; while @i < 100000 begin insert marks (what) values ('loop'); set @i += 1 end", "Analyze");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("The batch ran more than 100 statements with a plan", Error(run));
            await AssertUnchangedAsync();
        }

        [Theory]
        [InlineData("Estimate")]
        [InlineData("Analyze")]
        public async Task A_batch_without_a_plan_is_said_so(string plan)
        {
            var run = await RunAsync("select 1; print 'x'", plan);

            Assert.Equal("Failed", Status(run));
            Assert.Equal("SQL Server has no plan for this batch: no statement in it that ran reads or changes a table.", Error(run));
        }

        // A cached plan remembers the value it was compiled for, which is someone else's.
        [Fact]
        public async Task Another_sessions_parameter_value_is_not_shown()
        {
            await SetupAsync("exec find_item 987654");

            var explained = await RunAsync("select 1; exec find_item 5", "Estimate");
            var analyzed = await RunAsync("select name from items where id = 4", "Analyze");

            Assert.Contains("find_item", Cell(explained));
            Assert.DoesNotContain("987654", Cell(explained));
            Assert.DoesNotContain("ParameterCompiledValue", Cell(explained) + Cell(analyzed));
            Assert.Contains("ParameterRuntimeValue=\"(4)\"", Cell(analyzed));
        }

        [Theory]
        [InlineData("Estimate")]
        [InlineData("Analyze")]
        public async Task A_plan_over_the_limit_is_refused_with_its_size(string plan)
        {
            // About 1 KB for each condition.
            var conditions = string.Join(" or ", Enumerable.Range(1, 150).Select(i => $"(id = {i} and name like N'%{i}')"));

            var run = await RunLimitedAsync($"select * from smoke_items where {conditions}", plan);

            Assert.Equal("Failed", Status(run));
            Assert.Matches(@"^The plan is \d+ KB, more than this server's limit of 64 KB per row \(QueryExecution:MaxRowBytes\)\.$", Error(run));
        }

        [Fact]
        public async Task The_time_limit_stops_analyze_and_undoes_it()
        {
            var clock = Stopwatch.StartNew();
            var run = await RunLimitedAsync("update smoke_items set name = N'limit' where id = 1; waitfor delay '00:00:40'", "Analyze");

            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 20);
            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Stopped after 3 seconds", Error(run));
            var name = await SqlServerAppFixture.RunAsync(_session, _connectionId, "select name from smoke_items where id = 1", _hub);
            Assert.Equal("one", name.Batches[0].GetProperty("rows")[0][0].GetString());
        }

        private async Task<QueryRun> RunLimitedAsync(string sql, string plan)
        {
            var (session, _, _) = await _fixture.Limits.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            return await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub, plan: plan);
        }

        private Task<QueryRun> RunAsync(string sql, string plan = "None") => SqlServerAppFixture.RunAsync(_session, _connectionId, sql, _hub, PlanDb, plan);

        private async Task SetupAsync(string sql) => AssertCompleted(await RunAsync(sql));

        // Starts an Analyze, waits until the count asked for elsewhere isn't 0 (so the batch is at its wait), and stops it.
        private async Task<JsonElement> StopAsync(string sql, string running, Func<Task>? meanwhile = null)
        {
            var executionId = Guid.NewGuid().ToString();
            await SqlServerAppFixture.PostExecuteAsync(_session, _connectionId, sql, executionId, PlanDb, "Analyze").ShouldBeAsync(HttpStatusCode.Accepted);
            await WaitForAsync(running);
            if (meanwhile is not null)
            {
                await meanwhile();
            }
            await _session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
            return await _hub.WaitForFinishedAsync(executionId, Timeout);
        }

        private async Task WaitForAsync(string count)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if (await ElsewhereAsync(count) != "0")
                {
                    return;
                }
                await Task.Delay(100);
            }
            Assert.Fail($"Still 0 after 10 seconds: {count}");
        }

        // From another connection: a run in another database takes one from another pool. A lock left behind fails it.
        private async Task<string> ElsewhereAsync(string sql)
        {
            var run = await SqlServerAppFixture.RunAsync(_session, _connectionId, $"set lock_timeout 5000; {sql}", _hub);
            AssertCompleted(run);
            return run.Batches[0].GetProperty("rows")[0][0].ToString();
        }

        private async Task<string> ScalarAsync(string sql)
        {
            var run = await RunAsync(sql);
            AssertCompleted(run);
            return run.Batches[0].GetProperty("rows")[0][0].ToString();
        }

        private async Task AssertUnchangedAsync()
        {
            Assert.Equal("seed", await ScalarAsync("select string_agg(what, ', ') from marks"));
            Assert.Equal("1000", await ScalarAsync("select count(*) from items"));
        }

        private static void AssertCompleted(QueryRun run)
        {
            Assert.Equal("", Error(run));
            Assert.Equal("Completed", Status(run));
        }

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private static string Error(QueryRun run) => run.Finished.GetProperty("error").GetString() ?? "";

        private static string Cell(QueryRun run) => run.Batches[0].GetProperty("rows")[0][0].GetString()!;

        private static XElement PlanOf(QueryRun run) => XDocument.Parse(Cell(run)).Root!;

        private static IEnumerable<XElement> Named(XElement plan, string name) => plan.Descendants().Where(element => element.Name.LocalName == name);
    }
}
