using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Sqlite;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.Queries.RunQuery;
using MDBNavigator.Workbench.Infrastructure.QueryRuns;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MDBNavigator.API.Tests
{
    // A run limit that ends a run when a statement is over, and saved, but its last rows haven't been sent. Without HTTP, so that a test can hold
    // the browser's side still.
    public sealed class SqliteRunLimitTests : IDisposable
    {
        private const int Rows = 250;

        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mdbnav-tests-sqlite-limits-");

        private string File => Path.Combine(_folder.FullName, "a.db");

        public void Dispose() => _folder.Delete(recursive: true);

        [Theory]
        [InlineData(0, 50, "row limit for one run")]
        [InlineData(1, 0, "time limit for one run")]
        public async Task What_was_saved_before_a_run_limit_is_reported(int maxSeconds, int maxRows, string message)
        {
            Execute("create table t(id integer primary key, x)");
            var options = new SqliteOptions { AllowWrites = true };
            var provider = new SqliteProvider(new SqliteFolder(_folder.FullName, ["data_protection_keys", "saved_connections"], NullLogger<SqliteFolder>.Instance, allowWrites: true), new SqliteWorkPlaces(options));
            var browser = new Browser(async () =>
            {
                while ((long)Execute("select count(*) from t")! < Rows)
                {
                    await Task.Delay(20);
                }
                // Well past the time limit.
                await Task.Delay(maxSeconds * 3000);
            });
            var run = new QueryExecution(new Connector(provider), browser, new CommandExecutionRegistry(),
                new QueryExecutionOptions { BatchSize = 100, MaxRunSeconds = maxSeconds, MaxRowsPerRun = maxRows }, NullLogger<QueryExecution>.Instance);
            var values = string.Join(',', Enumerable.Range(0, Rows).Select(i => $"({i})"));

            await run.RunAsync(new RunQueryCommand("user:tab", "1", "run", "a.db", $"insert into t(x) values {values} returning id"), new CancellationTokenSource(), CancellationToken.None);

            Assert.Equal(CommandExecutionStatus.Failed, browser.Finished!.Status);
            Assert.Contains(message, browser.Finished.Error);
            Assert.Equal(Rows, Assert.Single(browser.Statements).RecordsAffected);
        }

        private object? Execute(string sql)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = File, Pooling = false }.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar();
        }

        private sealed class Connector(SqliteProvider provider) : IDatabaseConnector
        {
            public Task<IDatabaseClient> OpenAsync(string sessionId, string connectionId, string? databaseName = null, CancellationToken ct = default)
                => provider.ConnectAsync(new ConnectionSettings { ServerType = ServerType.SQLite, ServerName = "", UserName = "", Password = "" }, [], databaseName, ct);

            public ServerType? ServerTypeOf(string sessionId, string connectionId) => ServerType.SQLite;
        }

        private sealed class Browser(Func<Task> atTheFirstRows) : IBatchNotifier
        {
            private bool _hasRows;

            public List<StatementFinishedDto> Statements { get; } = [];
            public CommandFinishedDto? Finished { get; private set; }

            public Task SendStatementStarted(StatementStartedDto statement, string sessionId) => Task.CompletedTask;
            public Task SendNotice(NoticeDto notice, string sessionId) => Task.CompletedTask;

            public Task SendStatementFinished(StatementFinishedDto statement, string sessionId)
            {
                Statements.Add(statement);
                return Task.CompletedTask;
            }

            public Task SendBatchCommandResult(DatabaseCommandBatchResultDto command, string sessionId)
            {
                var isFirst = !_hasRows;
                _hasRows = true;
                return isFirst ? atTheFirstRows() : Task.CompletedTask;
            }

            public Task SendCommandFinished(CommandFinishedDto result, string sessionId)
            {
                Finished = result;
                return Task.CompletedTask;
            }
        }
    }
}
