using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    // One copy, on a worker and in the worker's own scope: runs it, reports progress, and always ends with exactly one
    // TableCopyFinished message. Mirrors QueryExecution.
    public class TableCopyExecution
    {
        private readonly TableCopyRunner _runner;
        private readonly ITableCopyNotifier _notifier;
        private readonly ICommandExecutionRegistry _registry;
        private readonly ILogger<TableCopyExecution> _logger;

        public TableCopyExecution(TableCopyRunner runner, ITableCopyNotifier notifier, ICommandExecutionRegistry registry,
            ILogger<TableCopyExecution> logger)
        {
            _runner = runner;
            _notifier = notifier;
            _registry = registry;
            _logger = logger;
        }

        // stoppingToken: the application is shutting down. cancellation: the user's Stop, or a disconnect of either server.
        public async Task RunAsync(StartTableCopyCommand command, CancellationTokenSource cancellation, CancellationToken stoppingToken)
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, cancellation.Token);
            var stopwatch = Stopwatch.StartNew();
            long? estimatedRows = null;
            var lastProgressMs = long.MinValue;

            TableCopyOutcome outcome;
            try
            {
                outcome = await _runner.RunAsync(command, OnStartedAsync, OnProgressAsync, linkedCts.Token);
            }
            finally
            {
                _registry.Complete(command.SessionId, command.CopyId, cancellation);
            }

            // Nothing was written unless the copy completed, so the columns that were not copied matter only then.
            await _notifier.SendFinished(new TableCopyFinishedDto
            {
                CopyId = command.CopyId,
                Status = outcome.Status,
                RowsCopied = outcome.RowsCopied,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                SkippedColumns = outcome.Status == CommandExecutionStatus.Completed ? outcome.SkippedColumns : [],
                Notes = outcome.Notes,
                Error = outcome.Error,
                ErrorCode = outcome.ErrorCode
            }, command.SessionId);

            async Task OnStartedAsync(TableCopyStarted started)
            {
                estimatedRows = started.EstimatedRows;
                // The first progress, with no rows yet, so the dialog can switch from "starting" to "running".
                lastProgressMs = stopwatch.ElapsedMilliseconds;
                await SendProgressSafelyAsync(command, 0, estimatedRows, lastProgressMs);
            }

            async Task OnProgressAsync(long copied)
            {
                var elapsed = stopwatch.ElapsedMilliseconds;
                if (elapsed - lastProgressMs >= TableCopyLimits.ProgressIntervalMs)
                {
                    lastProgressMs = elapsed;
                    await SendProgressSafelyAsync(command, copied, estimatedRows, elapsed);
                }
            }
        }

        // A progress message that can't be sent (the browser is gone) must not fail the copy.
        private async Task SendProgressSafelyAsync(StartTableCopyCommand command, long rowsCopied, long? estimatedRows, long elapsedMs)
        {
            try
            {
                await _notifier.SendProgress(new TableCopyProgressDto
                {
                    CopyId = command.CopyId,
                    RowsCopied = rowsCopied,
                    EstimatedRows = estimatedRows,
                    ElapsedMs = elapsedMs
                }, command.SessionId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Table copy {CopyId} could not send its progress: {Error}", command.CopyId, ex.GetType().Name);
            }
        }
    }
}
