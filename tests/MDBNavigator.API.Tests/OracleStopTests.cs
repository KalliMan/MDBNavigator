using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Oracle;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.Queries.RunQuery;
using MDBNavigator.Workbench.Infrastructure.QueryRuns;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // Stop, lost connections and commits that are not confirmed (spec, "Running scripts"; plan 2.21b, section 5). Most facts use the
    // provider without the app, as MongoStoppedRunTests does, so that they can hold a run at a chosen moment. Written once, run against
    // Oracle Free and XE.
    public abstract class OracleStopTests
    {
        private const string HeavyQuery = "select count(*) from run_big a, run_big b where a.id + b.id = 0";
        private const string NotSaved = "its changes won't be saved";

        private readonly OracleServerFixture _fixture;

        protected OracleStopTests(OracleServerFixture fixture) => _fixture = fixture;

        private static string Insert(int id) => $"insert into schema_runner.run_rows values ({id}, 'x')";

        private Task<long> SavedAsync(int id) => _fixture.ScalarAsync($"select count(*) from schema_runner.run_rows where id = {id}");

        private Task<long> HasValueAsync(int id, string value)
            => _fixture.ScalarAsync($"select count(*) from schema_runner.run_rows where id = {id} and v = '{value}'");

        // Runs a script to its end. The notices are collected also when it throws.
        private static async Task RunAsync(OracleClient client, string script, List<QueryNotice>? notices = null, CancellationToken ct = default,
            Action<QueryStreamItem>? onItem = null, int? commandTimeoutSeconds = null)
        {
            await foreach (var item in client.Queries.StreamQuery(script, 100, commandTimeoutSeconds: commandTimeoutSeconds,
                onNotice: notice => notices?.Add(notice), ct: ct))
            {
                onItem?.Invoke(item);
            }
        }

        private async Task InsertRowAsync(int id, string value = "before")
        {
            await using var client = await _fixture.OpenAsync();
            await RunAsync(client, $"insert into run_rows values ({id}, '{value}')");
        }

        // A client that has changed a row, has not committed it, and waits: its run is held after the last batch.
        private sealed class Holder : IAsyncDisposable
        {
            private readonly OracleClient _client;
            private readonly IAsyncEnumerator<QueryStreamItem> _run;
            private bool _released;

            private Holder(OracleClient client, IAsyncEnumerator<QueryStreamItem> run)
            {
                _client = client;
                _run = run;
            }

            public static async Task<Holder> LockAsync(OracleServerFixture fixture, int id)
            {
                var client = await fixture.OpenAsync();
                var run = client.Queries.StreamQuery($"savepoint a;\nupdate run_rows set v = 'held' where id = {id};\nselect 1 from dual", 100)
                    .GetAsyncEnumerator();
                while (await run.MoveNextAsync())
                {
                    if (run.Current is QueryBatch { IsLastBatch: true })
                    {
                        return new Holder(client, run);
                    }
                }
                throw new InvalidOperationException("The run ended before it could be held.");
            }

            // Ends the run, which rolls the change back and lets the row go.
            public async Task ReleaseAsync()
            {
                if (!_released)
                {
                    _released = true;
                    await _run.DisposeAsync();
                }
            }

            public async ValueTask DisposeAsync()
            {
                await ReleaseAsync();
                await _client.DisposeAsync();
            }
        }

        // Ends every statement of the user that is running, as an administrator would.
        private Task KillRunningAsync(string user) => _fixture.RunAsSystemAsync($$"""
            begin
              for s in (select sid, serial# as serial_number from v$session where username = upper('{{user}}') and status = 'ACTIVE') loop
                begin
                  execute immediate 'alter system kill session ''' || s.sid || ',' || s.serial_number || ''' immediate';
                exception when others then
                  -- "Marked for kill" is no failure.
                  if sqlcode != -31 then raise; end if;
                end;
              end loop;
            end;
            /
            """);

        [Fact]
        public async Task Stop_through_the_app_ends_a_heavy_query_and_saves_nothing_of_an_own_transaction()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(OracleServerFixture.RunnerUser, OracleServerFixture.UserPassword));
            await using var hub = await session.ListenAsync();
            var id = _fixture.NextId();
            var executionId = Guid.NewGuid().ToString();
            await OracleServerFixture.PostExecuteAsync(session, connectionId, $"insert into run_rows values ({id}, 'x');\nsavepoint a;\n{HeavyQuery}", executionId)
                .ShouldBeAsync(HttpStatusCode.Accepted);
            var clock = Stopwatch.StartNew();
            while (hub.Statements(executionId).Count < 3)
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "The query never began.");
                await Task.Delay(50);
            }
            await Task.Delay(500);

            clock.Restart();
            await session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
            var finished = await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(30));

            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"Took {clock.Elapsed}.");
            Assert.Equal(OracleQueryRunner.RolledBack, Assert.Single(hub.Notices(executionId)).GetProperty("message").GetString());
            Assert.Equal(0, await SavedAsync(id));
        }

        // The driver's Cancel doesn't end an update that waits for a locked row, and an ordinary user may not ask the server to.
        [Fact]
        public async Task An_update_that_waits_for_a_locked_row_is_given_up_and_never_saved()
        {
            var id = _fixture.NextId();
            await InsertRowAsync(id);
            await using var holder = await Holder.LockAsync(_fixture, id);
            await using var client = await _fixture.OpenAsync();
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var clock = Stopwatch.StartNew();

            var thrown = await Assert.ThrowsAsync<ChangesKeptException>(() => RunAsync(client, $"update run_rows set v = 'stopped' where id = {id}", ct: stop.Token));

            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(12));
            Assert.Contains(NotSaved, thrown.Message);
            Assert.False(client.Queries.ServerWork.IsCompleted);

            await holder.ReleaseAsync();

            await client.Queries.ServerWork.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(await _fixture.NothingRunsAsync(OracleServerFixture.RunnerUser, TimeSpan.FromSeconds(10)));
            Assert.Equal(1, await HasValueAsync(id, "before"));
        }

        [Fact]
        public async Task An_administrator_ends_the_waiting_update_with_cancel_sql()
        {
            var id = _fixture.NextId();
            await InsertRowAsync(id);
            await using var holder = await Holder.LockAsync(_fixture, id);
            await using var client = await _fixture.OpenAsync(OracleServerFixture.SystemUser, OracleServerFixture.Password);
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var clock = Stopwatch.StartNew();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(client, $"update schema_runner.run_rows set v = 'stopped' where id = {id}", ct: stop.Token));

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Took {clock.Elapsed}.");
            await holder.ReleaseAsync();
            Assert.Equal(1, await HasValueAsync(id, "before"));
        }

        [Fact]
        public async Task A_statement_that_was_given_up_keeps_its_users_place_until_the_server_is_done()
        {
            var id = _fixture.NextId();
            await InsertRowAsync(id);
            await using var holder = await Holder.LockAsync(_fixture, id);
            var registry = new CommandExecutionRegistry();
            var browser = new Browser();
            var run = new QueryExecution(new Connector(_fixture), browser, registry, new QueryExecutionOptions { BatchSize = 100 },
                NullLogger<QueryExecution>.Instance);
            var cancellation = registry.TryRegister("user:tab", "1", "run", maxPerUser: 1);
            Assert.NotNull(cancellation);
            var running = run.RunAsync(new RunQueryCommand("user:tab", "1", "run", OracleServerFixture.RunnerSchema, $"update run_rows set v = 'stopped' where id = {id}"),
                cancellation, CancellationToken.None);
            await Task.Delay(1000);

            registry.Cancel("user:tab", "run");
            await running.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(CommandExecutionStatus.Failed, browser.Finished!.Status);
            Assert.StartsWith("Stopped.", browser.Finished.Error);
            Assert.Null(registry.TryRegister("user:tab", "1", "next", maxPerUser: 1));
            Assert.Equal(1, registry.EndingRuns("user:tab"));

            await holder.ReleaseAsync();

            var clock = Stopwatch.StartNew();
            while (registry.TryRegister("user:tab", "1", "next", maxPerUser: 1) is null)
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "The place never became free.");
                await Task.Delay(100);
            }
        }

        [Fact]
        public async Task The_time_limit_of_one_statement_says_so()
        {
            await using var client = await _fixture.OpenAsync();

            var thrown = await Assert.ThrowsAsync<OracleDatabaseException>(() => RunAsync(client, HeavyQuery, commandTimeoutSeconds: 1));

            Assert.Equal("The statement was stopped after 1 seconds, this server's time limit for one statement.", thrown.Message);
        }

        [Fact]
        public async Task A_typed_commit_that_stop_overtook_never_runs()
        {
            var id = _fixture.NextId();
            await using var client = await _fixture.OpenAsync();
            var notices = new List<QueryNotice>();
            using var stop = new CancellationTokenSource();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(client, $"{Insert(id)};\ncommit", notices, stop.Token, item =>
            {
                if (item is StatementStarted { StatementIndex: 1 })
                {
                    stop.Cancel();
                }
            }));

            Assert.Equal(OracleQueryRunner.RolledBack, Assert.Single(notices).Message);
            Assert.Equal(0, await SavedAsync(id));
        }

        // Read before the rollback, so the lines come before the word about it.
        [Fact]
        public async Task What_a_block_printed_before_it_was_stopped_is_shown_and_nothing_is_saved()
        {
            var id = _fixture.NextId();
            await using var client = await _fixture.OpenAsync();
            var notices = new List<QueryNotice>();
            using var stop = new CancellationTokenSource();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(client,
                $"savepoint a;\n{Insert(id)};\nbegin dbms_output.put_line('before'); loop null; end loop; end;", notices, stop.Token, item =>
                {
                    if (item is StatementStarted { StatementIndex: 2 })
                    {
                        stop.CancelAfter(500);
                    }
                }));

            Assert.Equal(["before", OracleQueryRunner.RolledBack], notices.Select(notice => notice.Message));
            Assert.Equal(0, await SavedAsync(id));
        }

        // CANCEL SQL goes over a second connection, which can hang like the first one. The run doesn't wait for it.
        [Fact]
        public async Task A_second_connection_that_hangs_does_not_hold_a_stopped_run()
        {
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            var idle = await _fixture.OpenAsync(port: proxy.Port);
            await using var client = await _fixture.OpenAsync(port: proxy.Port);
            // Back into the pool, where CANCEL SQL will find it.
            await idle.DisposeAsync();
            using var stop = new CancellationTokenSource();
            var running = RunAsync(client, HeavyQuery, ct: stop.Token);
            await Task.Delay(1000);

            try
            {
                proxy.Stall();
                var clock = Stopwatch.StartNew();
                await stop.CancelAsync();

                await Assert.ThrowsAsync<ChangesKeptException>(() => running);

                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(13), $"Took {clock.Elapsed}.");
            }
            finally
            {
                // The query never heard of the Stop, and would run for hours.
                await KillRunningAsync(OracleServerFixture.RunnerUser);
            }
        }

        // For a column of an object type the driver asks the server about it, after the statement has been answered.
        [Fact]
        public async Task Stop_ends_a_run_whose_columns_cannot_be_described()
        {
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            await using var client = await _fixture.OpenAsync(port: proxy.Port);
            using var stop = new CancellationTokenSource();
            var running = RunAsync(client, "select p from run_points", ct: stop.Token, onItem: item =>
            {
                if (item is StatementStarted)
                {
                    proxy.StallAfter(1);
                    stop.CancelAfter(TimeSpan.FromSeconds(1));
                }
            });

            await Assert.ThrowsAsync<ChangesKeptException>(() => running.WaitAsync(TimeSpan.FromSeconds(30)));
        }

        // A block that waits for a locked row, in a script with its own transaction and an uncommitted insert before it.
        [Fact]
        public async Task A_block_that_is_given_up_says_what_becomes_of_the_earlier_changes()
        {
            var (locked, inserted) = (_fixture.NextId(), _fixture.NextId());
            await InsertRowAsync(locked);
            await using var holder = await Holder.LockAsync(_fixture, locked);
            await using var client = await _fixture.OpenAsync();
            var notices = new List<QueryNotice>();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));

            var thrown = await Assert.ThrowsAsync<ChangesKeptException>(() => RunAsync(client,
                $"{Insert(inserted)};\nsavepoint a;\nbegin update run_rows set v = 'stopped' where id = {locked}; end;\n/", notices, stop.Token));

            Assert.EndsWith(OracleQueryRunner.SavedOnlyWithIt, thrown.Message);
            Assert.Null(thrown.InnerException);
            Assert.Empty(notices);
            await holder.ReleaseAsync();
            await client.Queries.ServerWork.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, await SavedAsync(inserted));
        }

        [Fact]
        public async Task A_statement_given_up_at_its_time_limit_says_so()
        {
            var id = _fixture.NextId();
            await InsertRowAsync(id);
            await using var holder = await Holder.LockAsync(_fixture, id);
            await using var client = await _fixture.OpenAsync();

            var thrown = await Assert.ThrowsAsync<ChangesKeptException>(
                () => RunAsync(client, $"update run_rows set v = 'stopped' where id = {id}", commandTimeoutSeconds: 1));

            Assert.Equal("The statement was stopped after 1 seconds, this server's time limit for one statement.", thrown.InnerException?.Message);
            Assert.Contains(NotSaved, thrown.Message);
            await holder.ReleaseAsync();
            await client.Queries.ServerWork.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, await HasValueAsync(id, "before"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_commit_that_the_server_does_not_confirm_is_said_to_be_unknown(bool deliver)
        {
            var id = _fixture.NextId();
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            await using var client = await _fixture.OpenAsync(port: proxy.Port);

            var thrown = await Assert.ThrowsAsync<ChangesKeptException>(() => RunAsync(client, Insert(id), onItem: item =>
            {
                if (item is StatementStarted)
                {
                    // The first piece is the insert, the second the commit.
                    proxy.Arm(2, deliver);
                }
            }));

            Assert.Equal(OracleQueryRunner.SavingUnknown, thrown.Message);
            Assert.True(await _fixture.NothingRunsAsync(OracleServerFixture.RunnerUser, TimeSpan.FromSeconds(10)));
            Assert.Equal(deliver ? 1 : 0, await SavedAsync(id));
        }

        [Fact]
        public async Task A_typed_commit_that_hangs_is_waited_for_ten_seconds_after_stop()
        {
            var id = _fixture.NextId();
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            await using var client = await _fixture.OpenAsync(port: proxy.Port);
            using var stop = new CancellationTokenSource();
            var clock = new Stopwatch();

            var thrown = await Assert.ThrowsAsync<ChangesKeptException>(() => RunAsync(client, $"{Insert(id)};\ncommit", ct: stop.Token, onItem: item =>
            {
                if (item is StatementStarted { StatementIndex: 1 })
                {
                    proxy.Stall();
                    clock.Start();
                    stop.CancelAfter(TimeSpan.FromSeconds(1));
                }
            }));

            Assert.Equal(OracleQueryRunner.SavingUnknown, thrown.Message);
            // A second until Stop, and ten after it.
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(13));
        }

        [Theory]
        [InlineData("commit")]
        [InlineData("savepoint a;\nbegin commit; end;\n/")]
        public async Task A_commit_whose_answer_is_lost_is_not_said_to_be_rolled_back(string end)
        {
            var id = _fixture.NextId();
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            await using var client = await _fixture.OpenAsync(port: proxy.Port);
            var script = $"{Insert(id)};\n{end}";
            var last = OracleScriptSplitter.Split(script).Statements.Count - 1;
            var notices = new List<QueryNotice>();

            var thrown = await Assert.ThrowsAsync<ChangesKeptException>(() => RunAsync(client, script, notices, onItem: item =>
            {
                if (item is StatementStarted started && started.StatementIndex == last)
                {
                    proxy.Arm(1, deliver: true);
                }
            }));

            Assert.Equal(OracleQueryRunner.SavingUnknown, thrown.Message);
            Assert.Empty(notices);
            Assert.True(await _fixture.NothingRunsAsync(OracleServerFixture.RunnerUser, TimeSpan.FromSeconds(10)));
            Assert.Equal(1, await SavedAsync(id));
        }

        [Fact]
        public async Task A_killed_session_is_said_to_be_lost()
        {
            var id = _fixture.NextId();
            await using var client = await _fixture.OpenAsync();
            var notices = new List<QueryNotice>();
            var running = RunAsync(client, $"{Insert(id)};\nsavepoint a;\n{HeavyQuery}", notices);
            await Task.Delay(1000);

            await KillRunningAsync(OracleServerFixture.RunnerUser);

            var thrown = await Assert.ThrowsAsync<OracleDatabaseException>(() => running);
            Assert.StartsWith("The connection to the server was lost while the statement was running.", thrown.Message);
            Assert.Equal(OracleQueryRunner.RolledBack, Assert.Single(notices).Message);
            Assert.Equal(0, await SavedAsync(id));
        }

        // Every statement that was reported as finished is saved, and no other one, wherever Stop comes.
        [Fact]
        public async Task Stop_at_random_moments_saves_exactly_the_statements_that_finished()
        {
            var random = new Random(1);
            var runs = Enumerable.Range(0, 60).Select(_ => (A: _fixture.NextId(), B: _fixture.NextId(), Milliseconds: random.Next(0, 61))).ToArray();
            var finished = 0;
            using var atOnce = new SemaphoreSlim(6, 6);

            await Task.WhenAll(runs.Select(async run =>
            {
                await atOnce.WaitAsync();
                try
                {
                    await using var client = await _fixture.OpenAsync();
                    using var stop = new CancellationTokenSource();
                    stop.CancelAfter(run.Milliseconds);
                    await RunAsync(client, $"{Insert(run.A)};\n{Insert(run.B)};", ct: stop.Token, onItem: item =>
                    {
                        if (item is StatementFinished)
                        {
                            Interlocked.Increment(ref finished);
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    atOnce.Release();
                }
            }));

            var ids = string.Join(',', runs.SelectMany(run => new[] { run.A, run.B }));
            Assert.Equal(finished, await _fixture.ScalarAsync($"select count(*) from schema_runner.run_rows where id in ({ids})"));
        }

        private sealed class Connector(OracleServerFixture fixture) : IDatabaseConnector
        {
            public async Task<IDatabaseClient> OpenAsync(string sessionId, string connectionId, string? databaseName = null, CancellationToken ct = default)
                => await fixture.OpenAsync();

            public ServerType? ServerTypeOf(string sessionId, string connectionId) => ServerType.Oracle;
        }

        private sealed class Browser : IBatchNotifier
        {
            public CommandFinishedDto? Finished { get; private set; }

            public Task SendStatementStarted(StatementStartedDto statement, string sessionId) => Task.CompletedTask;
            public Task SendStatementFinished(StatementFinishedDto statement, string sessionId) => Task.CompletedTask;
            public Task SendNotice(NoticeDto notice, string sessionId) => Task.CompletedTask;
            public Task SendBatchCommandResult(DatabaseCommandBatchResultDto command, string sessionId) => Task.CompletedTask;

            public Task SendCommandFinished(CommandFinishedDto result, string sessionId)
            {
                Finished = result;
                return Task.CompletedTask;
            }
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleStopTestsOnFree : OracleStopTests
    {
        public OracleStopTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleStopTestsOnXe : OracleStopTests
    {
        public OracleStopTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
