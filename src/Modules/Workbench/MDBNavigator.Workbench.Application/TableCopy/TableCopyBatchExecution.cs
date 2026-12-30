using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopyBatch;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    // Several tables, one after another, on one worker and in the worker's own scope. Each is all or nothing by itself: there is no
    // transaction around them, because MySQL and MariaDB can't make tables in one. Always ends with exactly one
    // TableCopyBatchFinished message, which has the outcome of every table.
    public class TableCopyBatchExecution
    {
        private readonly TableCopyRunner _runner;
        private readonly IDatabaseConnector _connector;
        private readonly ITableCopyNotifier _notifier;
        private readonly ICommandExecutionRegistry _registry;
        private readonly ILogger<TableCopyBatchExecution> _logger;

        public TableCopyBatchExecution(TableCopyRunner runner, IDatabaseConnector connector, ITableCopyNotifier notifier,
            ICommandExecutionRegistry registry, ILogger<TableCopyBatchExecution> logger)
        {
            _runner = runner;
            _connector = connector;
            _notifier = notifier;
            _registry = registry;
            _logger = logger;
        }

        // stoppingToken: the application is shutting down. cancellation: the user's Stop, or a disconnect of either server.
        public async Task RunAsync(StartTableCopyBatchCommand command, CancellationTokenSource cancellation, CancellationToken stoppingToken)
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, cancellation.Token);
            var token = linkedCts.Token;
            var stopwatch = Stopwatch.StartNew();
            var results = command.Tables
                .Select(table => new TableCopyBatchTableDto { Table = table, Status = BatchTableStatus.NotStarted }).ToArray();
            var tokenWasCancelled = false;

            // Of the table being copied.
            var index = 0;
            long? estimatedRows = null;
            var lastProgressMs = long.MinValue;

            try
            {
                for (; index < results.Length && !token.IsCancellationRequested; index++)
                {
                    estimatedRows = null;
                    var table = command.Tables[index];
                    var outcome = await _runner.RunAsync(new StartTableCopyCommand(command.SessionId, command.CopyId,
                        command.SourceConnectionId, command.SourceDatabase, command.SourceSchema, table,
                        command.TargetConnectionId, command.TargetDatabase, command.TargetSchema, table,
                        TableCopyMode.Create), OnStartedAsync, OnProgressAsync, token);

                    results[index] = ResultOf(table, outcome);
                    await SendSafelyAsync(command, () => _notifier.SendBatchTableFinished(new TableCopyBatchTableFinishedDto
                    {
                        CopyId = command.CopyId,
                        Index = index,
                        Table = results[index]
                    }, command.SessionId));

                    // Every later table would fail in the same way, each perhaps only after a timeout.
                    if (outcome.CouldNotOpen)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                // The runner never throws, so this is a fault of the app. The tables that are done stay in the result.
                _logger.LogError("Table copy batch {CopyId} failed unexpectedly: {Error}", command.CopyId, LoggedError.Details(ex));
            }
            finally
            {
                // Before Complete, which disposes the source.
                tokenWasCancelled = token.IsCancellationRequested;
                _registry.Complete(command.SessionId, command.CopyId, cancellation);
            }

            await _notifier.SendBatchFinished(new TableCopyBatchFinishedDto
            {
                CopyId = command.CopyId,
                Status = results.All(result => result.Status == BatchTableStatus.Completed) ? CommandExecutionStatus.Completed
                    : tokenWasCancelled ? CommandExecutionStatus.Cancelled
                    : CommandExecutionStatus.Failed,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                Tables = results
            }, command.SessionId);

            async Task OnStartedAsync(TableCopyStarted started)
            {
                estimatedRows = started.EstimatedRows;
                // Each table's first progress, with no rows yet, so the dialog can show which one it is.
                await SendProgressAsync(0, stopwatch.ElapsedMilliseconds);
            }

            async Task OnProgressAsync(long copied)
            {
                var elapsed = stopwatch.ElapsedMilliseconds;
                if (elapsed - lastProgressMs >= TableCopyLimits.ProgressIntervalMs)
                {
                    await SendProgressAsync(copied, elapsed);
                }
            }

            async Task SendProgressAsync(long rowsCopied, long elapsedMs)
            {
                lastProgressMs = elapsedMs;
                // Only for the lookup, which keeps a connection from expiring as unused: a table can take longer than that, and the
                // next one has to open both again.
                _ = _connector.ServerTypeOf(command.SessionId, command.SourceConnectionId);
                _ = _connector.ServerTypeOf(command.SessionId, command.TargetConnectionId);

                await SendSafelyAsync(command, () => _notifier.SendBatchProgress(new TableCopyBatchProgressDto
                {
                    CopyId = command.CopyId,
                    Index = index,
                    RowsCopied = rowsCopied,
                    EstimatedRows = estimatedRows,
                    ElapsedMs = elapsedMs
                }, command.SessionId));
            }
        }

        private static TableCopyBatchTableDto ResultOf(string table, TableCopyOutcome outcome) => new()
        {
            Table = table,
            Status = outcome.Status switch
            {
                CommandExecutionStatus.Completed => BatchTableStatus.Completed,
                CommandExecutionStatus.Cancelled => BatchTableStatus.Cancelled,
                _ => BatchTableStatus.Failed
            },
            RowsCopied = outcome.RowsCopied,
            // About a table that is there.
            Notes = outcome.Status == CommandExecutionStatus.Completed ? outcome.Notes : [],
            Error = outcome.Error,
            ErrorCode = outcome.ErrorCode
        };

        // A message that can't be sent (the browser is gone) must not end the batch. The last one has every outcome again.
        private async Task SendSafelyAsync(StartTableCopyBatchCommand command, Func<Task> send)
        {
            try
            {
                await send();
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Table copy batch {CopyId} could not send its progress: {Error}", command.CopyId, ex.GetType().Name);
            }
        }
    }
}
