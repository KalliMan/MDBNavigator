using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.TableCopy;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopyBatch;
using Microsoft.Extensions.Logging.Abstractions;

namespace MDBNavigator.API.Tests
{
    // The rehearsal of a copy (TableCopyRunner.CheckAsync) and what a batch does before its first table, where a database can't be
    // made to do it at the right moment: a Stop between two steps, and each way the deletion can fail. No database.
    public class TableCopyBatchPreparationTests
    {
        private static StartTableCopyCommand One(TableCopyMode mode) => new("s", "c", "from", "db", "public", "a", "to", "db", "public", "a", mode);

        private static StartTableCopyBatchCommand Batch(BatchCopyMode mode, params string[] tables) => new("s", "c", "from", "db", "public", "to", "db", "public", tables, mode);

        private static TableCopyRunner Runner(Server server) => new(server, NullLogger<TableCopyRunner>.Instance);

        private static async Task<(BatchPreparation Preparation, List<string> Steps)> Prepare(Server server, StartTableCopyBatchCommand command,
            CancellationToken token = default, Action<BatchStep>? onStep = null)
        {
            var steps = new List<string>();
            var preparation = await new TableCopyBatchPreparation(server, Runner(server), NullLogger<TableCopyBatchPreparation>.Instance)
                .RunAsync(command, (step, place) =>
                {
                    steps.Add($"{step} {place}");
                    onStep?.Invoke(step);
                    return Task.CompletedTask;
                }, token);
            return (preparation, steps);
        }

        // ---- CheckAsync ----

        [Fact]
        public async Task A_rehearsal_is_only_for_an_existing_table()
            => await Assert.ThrowsAsync<ArgumentException>(() => Runner(new Server()).CheckAsync(One(TableCopyMode.Create), default));

        // A provider may wrap what onStarted throws.
        [Fact]
        public async Task A_copy_that_got_to_its_rows_is_checked()
        {
            var server = new Server { Wraps = true };

            var outcome = await Runner(server).CheckAsync(One(TableCopyMode.Append), default);

            Assert.Equal((CommandExecutionStatus.Completed, 0L, null), (outcome.Status, outcome.RowsCopied, outcome.Error));
            Assert.Equal(0, server.RowsWritten);
        }

        [Fact]
        public async Task A_copy_that_fails_before_its_rows_is_not()
        {
            var server = new Server { CopyFails = _ => new InvalidScriptException("No such column.") };

            var outcome = await Runner(server).CheckAsync(One(TableCopyMode.Append), default);

            Assert.Equal((CommandExecutionStatus.Failed, "No such column."), (outcome.Status, outcome.Error));
        }

        // ---- The preparation ----

        [Fact]
        public async Task Every_table_is_checked_and_then_emptied_the_other_way_round()
        {
            var server = new Server { Keys = [new("public", "child", "public", "parent")] };

            var (preparation, steps) = await Prepare(server, Batch(BatchCopyMode.Replace, "child", "parent"));

            Assert.Equal([1, 0], preparation.Places);
            Assert.Equal((BatchOldRows.Deleted, null), (preparation.OldRows, preparation.Error));
            Assert.Equal(["Checking 1", "Checking 0", "Emptying 0"], steps);
            Assert.Equal(["child,parent"], server.Emptied);
        }

        [Theory]
        [InlineData(BatchCopyMode.Create)]
        [InlineData(BatchCopyMode.Append)]
        public async Task Only_a_replace_checks_and_deletes(BatchCopyMode mode)
        {
            var server = new Server { Keys = [new("public", "a", "public", "b"), new("public", "b", "public", "a"), new("public", "x", "public", "a")] };

            var (preparation, steps) = await Prepare(server, Batch(mode, "a", "b"));

            Assert.Equal((null, null), (preparation.OldRows, preparation.Error));
            Assert.Equal(2, preparation.Places.Count);
            Assert.Empty(steps);
            Assert.Empty(server.Emptied);
            Assert.Equal(mode == BatchCopyMode.Create ? 0 : 1, server.Opened);
        }

        [Fact]
        public async Task A_table_whose_check_fails_ends_it()
        {
            var server = new Server { CopyFails = table => table == "b" ? new InvalidScriptException("No such column.") : null };

            var (preparation, _) = await Prepare(server, Batch(BatchCopyMode.Replace, "a", "b", "c"));

            Assert.Empty(preparation.Places);
            Assert.Equal((BatchOldRows.Kept, "The rows of b can't be replaced, so nothing was deleted."), (preparation.OldRows, preparation.Error));
            Assert.Equal((1, "No such column."), (preparation.RefusedPlace, preparation.Refusal!.Error));
            Assert.Empty(server.Emptied);
        }

        // CheckAsync says Completed once it got to the rows, also when Stop came in that moment.
        [Fact]
        public async Task A_stop_during_the_last_check_deletes_nothing()
        {
            using var stop = new CancellationTokenSource();
            var server = new Server { OnRows = stop.Cancel };

            var (preparation, _) = await Prepare(server, Batch(BatchCopyMode.Replace, "a"), stop.Token);

            Assert.Equal((BatchOldRows.Kept, null, null), (preparation.OldRows, preparation.Error, preparation.RefusedPlace));
            Assert.Empty(preparation.Places);
            Assert.Empty(server.Emptied);
        }

        [Fact]
        public async Task A_stop_right_before_the_deletion_deletes_nothing()
        {
            using var stop = new CancellationTokenSource();
            var server = new Server();

            var (preparation, _) = await Prepare(server, Batch(BatchCopyMode.Replace, "a"), stop.Token, step =>
            {
                if (step == BatchStep.Emptying)
                {
                    stop.Cancel();
                }
            });

            Assert.Equal((BatchOldRows.Kept, null), (preparation.OldRows, preparation.Error));
            Assert.Empty(server.Emptied);
        }

        public static TheoryData<Exception, BatchCopyMode, string, string?, BatchOldRows?> Failures => new()
        {
            { new InvalidScriptException("The disk is full"), BatchCopyMode.Replace, "The disk is full. Nothing was deleted.", null, BatchOldRows.Kept },
            { new InvalidScriptException("Rows of a stayed. Nothing was deleted."), BatchCopyMode.Replace, "Rows of a stayed. Nothing was deleted.", null, BatchOldRows.Kept },
            { new InvalidOperationException("Something broke."), BatchCopyMode.Replace, "Something broke. Nothing was deleted.", null, BatchOldRows.Kept },
            { new InvalidScriptException("The keys can't be read."), BatchCopyMode.Append, "The keys can't be read.", null, null },
            { new ChangesKeptException("Who knows.", null), BatchCopyMode.Replace, "Who knows.", "OutcomeUnknown", BatchOldRows.Unknown },
            { new NotConnectedException("to"), BatchCopyMode.Replace, new NotConnectedException("to").Message, "NotConnected", BatchOldRows.Kept }
        };

        [Theory]
        [MemberData(nameof(Failures))]
        public async Task What_is_said_when_it_fails(Exception failure, BatchCopyMode mode, string error, string? code, BatchOldRows? oldRows)
        {
            var server = mode == BatchCopyMode.Append ? new Server { KeysFail = failure } : new Server { EmptyFails = failure };

            var (preparation, _) = await Prepare(server, Batch(mode, "a"));

            Assert.Empty(preparation.Places);
            Assert.Equal((error, code, oldRows), (preparation.Error, preparation.ErrorCode, preparation.OldRows));
        }

        // Both ends of every copy. A copy does what a provider's does up to the rows: onStarted, and then writes them.
        private sealed class Server : IDatabaseConnector, IDatabaseClient, ITableCopier, ITableSetWriter
        {
            public TableSetKey[] Keys { get; init; } = [];
            public Func<string, Exception?> CopyFails { get; init; } = _ => null;
            public Exception? KeysFail { get; init; }
            public Exception? EmptyFails { get; init; }
            public bool Wraps { get; init; }
            public Action? OnRows { get; init; }
            public int Opened { get; private set; }
            public int RowsWritten { get; private set; }
            public List<string> Emptied { get; } = [];

            public Task<IDatabaseClient> OpenAsync(string sessionId, string connectionId, string? databaseName = null, CancellationToken ct = default)
            {
                Opened++;
                return Task.FromResult<IDatabaseClient>(this);
            }

            public async Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec, Func<TableCopyStarted, Task> onStarted,
                Func<long, Task> onProgress, CancellationToken ct = default)
            {
                if (CopyFails(spec.SourceTable) is { } failure)
                {
                    throw failure;
                }
                OnRows?.Invoke();
                try
                {
                    await onStarted(new TableCopyStarted { EstimatedRows = 1, SkippedColumns = [] });
                }
                catch (Exception ex) when (Wraps)
                {
                    throw new InvalidOperationException("Wrapped.", ex);
                }
                RowsWritten++;
                return new TableCopyResult { RowsCopied = 1, SkippedColumns = [] };
            }

            public Task<TableSetKeys> ReadKeys(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
                => KeysFail is null ? Task.FromResult(new TableSetKeys { IgnoreCase = false, Keys = Keys }) : throw KeysFail;

            public Task Empty(string schema, IReadOnlyList<string> tables, CancellationToken ct = default)
            {
                if (EmptyFails is not null)
                {
                    throw EmptyFails;
                }
                Emptied.Add(string.Join(",", tables));
                return Task.CompletedTask;
            }

            public ServerType? ServerTypeOf(string sessionId, string connectionId) => ServerType.PostgreSQL;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            public string DataSource => "";
            public ServerType ServerType => ServerType.PostgreSQL;
            public string ProductName => "";
            public ITableCopier TableCopy => this;
            public ITableSetWriter TableSets => this;
            public ISchemaReader Schema => throw new NotSupportedException();
            public IScriptGenerator Scripts => throw new NotSupportedException();
            public IQueryRunner Queries => throw new NotSupportedException();
            public IActivityReader Activity => throw new NotSupportedException();
            public ITableEditor TableData => throw new NotSupportedException();
            public ITableImporter TableImport => throw new NotSupportedException();
            public ITableTransferReader TransferReader => throw new NotSupportedException();
            public ITableTransferWriter TransferWriter => throw new NotSupportedException();
            public IObjectConverter Conversion => throw new NotSupportedException();
        }
    }
}
