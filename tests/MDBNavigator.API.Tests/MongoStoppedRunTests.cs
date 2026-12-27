using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.MongoDb;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.Queries.RunQuery;
using MDBNavigator.Workbench.Infrastructure.QueryRuns;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // A stopped run and its user's place: FerretDB works on, MongoDB doesn't. Without HTTP, so that a test can ask the registry right when
    // the run has ended.
    public abstract class MongoStoppedRunTests
    {
        private protected const string Session = "user:tab";

        private readonly MongoServerFixture _fixture;
        private protected readonly CommandExecutionRegistry Registry = new();

        protected MongoStoppedRunTests(MongoServerFixture fixture) => _fixture = fixture;

        // Starts the slow command, stops it once the server works on it, and waits for the run's end.
        private protected async Task StopSlowRunAsync()
        {
            var browser = new Browser();
            var run = new QueryExecution(new Connector(_fixture), browser, Registry,
                new QueryExecutionOptions { BatchSize = 100, MaxRunSeconds = 5 }, NullLogger<QueryExecution>.Instance);
            var cancellation = Registry.TryRegister(Session, "1", "run", maxPerUser: 1);
            Assert.NotNull(cancellation);
            // What an earlier test left behind must not be taken for this command.
            await UntilRunningAsync(expected: false, TimeSpan.FromSeconds(20));

            var running = run.RunAsync(new RunQueryCommand(Session, "1", "run", MongoServerFixture.RunDatabase, MongoQueryTests.Slow), cancellation, CancellationToken.None);
            await UntilRunningAsync(expected: true, TimeSpan.FromSeconds(20));
            var clock = Stopwatch.StartNew();
            Registry.Cancel(Session, "run");
            await running.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"Took {clock.Elapsed}.");
            Assert.Equal(CommandExecutionStatus.Cancelled, browser.Finished!.Status);
        }

        private protected CancellationTokenSource? RegisterNext() => Registry.TryRegister(Session, "1", "next", maxPerUser: 1);

        private protected async Task UntilRunningAsync(bool expected, TimeSpan timeout)
        {
            var clock = Stopwatch.StartNew();
            while (await _fixture.RunningAsync("numbers") > 0 != expected)
            {
                Assert.True(clock.Elapsed < timeout, expected ? "The command never began." : "The server still works on the command.");
                await Task.Delay(100);
            }
        }

        private sealed class Connector(MongoServerFixture fixture) : IDatabaseConnector
        {
            public async Task<IDatabaseClient> OpenAsync(string sessionId, string connectionId, string? databaseName = null, CancellationToken ct = default)
            {
                var settings = new ConnectionSettings
                {
                    ServerType = ServerType.MongoDB,
                    ServerName = fixture.Host,
                    Port = fixture.Port,
                    UserName = MongoServerFixture.RootUser,
                    Password = MongoServerFixture.RootPassword
                };
                return await new MongoProvider().ConnectAsync(settings, await Dns.GetHostAddressesAsync(fixture.Host, ct), databaseName, ct);
            }

            public ServerType? ServerTypeOf(string sessionId, string connectionId) => ServerType.MongoDB;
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

    [Collection(MongoCollection.Name)]
    public sealed class MongoStoppedRunTestsOnMongoDb : MongoStoppedRunTests
    {
        public MongoStoppedRunTestsOnMongoDb(MongoAppFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task A_stopped_run_frees_its_place_at_once()
        {
            await StopSlowRunAsync();

            Assert.Equal(0, Registry.EndingRuns(Session));
            Assert.NotNull(RegisterNext());
        }
    }

    [Collection(FerretDbCollection.Name)]
    public sealed class MongoStoppedRunTestsOnFerretDb : MongoStoppedRunTests
    {
        public MongoStoppedRunTestsOnFerretDb(FerretDbAppFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task A_stopped_run_keeps_its_place_until_the_server_has_ended_it()
        {
            await StopSlowRunAsync();

            Assert.Null(RegisterNext());
            Assert.Equal(1, Registry.EndingRuns(Session));

            await UntilRunningAsync(expected: false, TimeSpan.FromSeconds(15));
            var clock = Stopwatch.StartNew();
            while (RegisterNext() is null)
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), "The place never became free.");
                await Task.Delay(100);
            }
            Assert.Equal(0, Registry.EndingRuns(Session));
        }
    }
}
