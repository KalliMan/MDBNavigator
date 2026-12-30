using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.Queries.RunQuery;
using MDBNavigator.Workbench.Infrastructure.QueryRuns;
using Microsoft.Extensions.Logging.Abstractions;
using System.Runtime.CompilerServices;

namespace MDBNavigator.API.Tests
{
    // What the run passes on to a provider and to the browser, with a provider that only plays a part. No container.
    public class GrowingColumnsTests
    {
        private static readonly ColumnInfo Id = new("_id", DbTypeCategory.Number, "int");

        private static QueryBatch Batch(int index, bool isLast, params ColumnInfo[]? columns) => new()
        {
            StatementIndex = 0,
            ResultSetIndex = 0,
            IsFirstBatch = index == 0,
            IsLastBatch = isLast,
            BatchIndex = index,
            Columns = columns,
            Rows = []
        };

        [Fact]
        public async Task Columns_that_come_with_a_later_batch_reach_the_browser()
        {
            var runner = new Runner(Batch(0, false, Id), Batch(1, false, null), Batch(2, true, Id with { DataTypeName = "mixed" }, new("note", DbTypeCategory.Json, "document")));

            var browser = await RunAsync(runner, new QueryExecutionOptions());

            Assert.Equal(["0 _id Number int", "-", "0 _id Number mixed, 1 note Json document"], browser.Batches.Select(batch => batch.Fields is null ? "-"
                : string.Join(", ", batch.Fields.Select(field => $"{field.Index} {field.FieldName} {field.Category} {field.DataTypeName}"))));
        }

        [Fact]
        public async Task A_provider_is_told_how_long_the_run_may_take()
        {
            var runner = new Runner(Batch(0, true, Id));

            await RunAsync(runner, new QueryExecutionOptions { MaxRunSeconds = 60 });

            Assert.InRange(runner.TimeLeft!.Value.TotalSeconds, 50, 60);
        }

        [Fact]
        public async Task Without_a_limit_there_is_nothing_to_tell()
        {
            var runner = new Runner(Batch(0, true, Id));

            await RunAsync(runner, new QueryExecutionOptions());

            Assert.Null(runner.TimeLeft);
        }

        private static async Task<Browser> RunAsync(Runner runner, QueryExecutionOptions options)
        {
            var browser = new Browser();
            var run = new QueryExecution(new Connector(runner), browser, new CommandExecutionRegistry(), options, NullLogger<QueryExecution>.Instance);
            await run.RunAsync(new RunQueryCommand("user:tab", "1", "run", "db", "text"), new CancellationTokenSource(), CancellationToken.None);
            Assert.Equal(CommandExecutionStatus.Completed, browser.Finished!.Status);
            return browser;
        }

        private sealed class Runner(params QueryBatch[] batches) : IQueryRunner
        {
            public TimeSpan? TimeLeft { get; private set; }

            public void LimitRun(TimeSpan timeLeft) => TimeLeft = timeLeft;

            public async IAsyncEnumerable<QueryStreamItem> StreamQuery(string script, int batchSize, int? commandTimeoutSeconds = null, int? maxRowsPerResultSet = null,
                int? maxRowBytes = null, QueryStreamStats? stats = null, Action<QueryNotice>? onNotice = null, [EnumeratorCancellation] CancellationToken ct = default)
            {
                foreach (var batch in batches)
                {
                    await Task.Yield();
                    yield return batch;
                }
            }

            public IAsyncEnumerable<QueryStreamItem> StreamPlan(string script, bool analyze, int? commandTimeoutSeconds = null, int? maxRowBytes = null, CancellationToken ct = default)
                => throw new NotSupportedException();
        }

        private sealed class Connector(IQueryRunner runner) : IDatabaseConnector
        {
            public Task<IDatabaseClient> OpenAsync(string sessionId, string connectionId, string? databaseName = null, CancellationToken ct = default)
                => Task.FromResult<IDatabaseClient>(new Client(runner));

            public ServerType? ServerTypeOf(string sessionId, string connectionId) => ServerType.MongoDB;
        }

        private sealed class Client(IQueryRunner runner) : IDatabaseClient
        {
            public string DataSource => "";
            public ServerType ServerType => ServerType.MongoDB;
            public string ProductName => "";
            public IQueryRunner Queries => runner;
            public ISchemaReader Schema => throw new NotSupportedException();
            public IScriptGenerator Scripts => throw new NotSupportedException();
            public IActivityReader Activity => throw new NotSupportedException();
            public ITableEditor TableData => throw new NotSupportedException();
            public ITableCopier TableCopy => throw new NotSupportedException();
            public ITableImporter TableImport => throw new NotSupportedException();
            public ITableTransferReader TransferReader => throw new NotSupportedException();
            public ITableTransferWriter TransferWriter => throw new NotSupportedException();
            public ITableSetWriter TableSets => throw new NotSupportedException();
            public IObjectConverter Conversion => throw new NotSupportedException();
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class Browser : IBatchNotifier
        {
            public List<DatabaseCommandBatchResultDto> Batches { get; } = [];
            public CommandFinishedDto? Finished { get; private set; }

            public Task SendStatementStarted(StatementStartedDto statement, string sessionId) => Task.CompletedTask;
            public Task SendStatementFinished(StatementFinishedDto statement, string sessionId) => Task.CompletedTask;
            public Task SendNotice(NoticeDto notice, string sessionId) => Task.CompletedTask;

            public Task SendBatchCommandResult(DatabaseCommandBatchResultDto command, string sessionId)
            {
                Batches.Add(command);
                return Task.CompletedTask;
            }

            public Task SendCommandFinished(CommandFinishedDto result, string sessionId)
            {
                Finished = result;
                return Task.CompletedTask;
            }
        }
    }
}
