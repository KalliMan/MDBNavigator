using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;
using Microsoft.Extensions.Logging;
using System.Data.Common;
using System.Diagnostics;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    // One copy, on a worker and in the worker's own scope: opens both databases, copies, reports progress, and always
    // ends with exactly one TableCopyFinished message. Mirrors QueryExecution.
    public class TableCopyExecution
    {
        // TableCopyFinishedDto.ErrorCode: "nothing was written" can't be said.
        private const string OutcomeUnknown = "OutcomeUnknown";

        private readonly IDatabaseConnector _connector;
        private readonly ITableCopyNotifier _notifier;
        private readonly ICommandExecutionRegistry _registry;
        private readonly ILogger<TableCopyExecution> _logger;
        private readonly IDatabaseErrorDescriber? _errorDescriber;

        public TableCopyExecution(IDatabaseConnector connector, ITableCopyNotifier notifier, ICommandExecutionRegistry registry,
            ILogger<TableCopyExecution> logger, IDatabaseErrorDescriber? errorDescriber = null)
        {
            _connector = connector;
            _notifier = notifier;
            _registry = registry;
            _logger = logger;
            _errorDescriber = errorDescriber;
        }

        // stoppingToken: the application is shutting down. cancellation: the user's Stop, or a disconnect of either server.
        public async Task RunAsync(StartTableCopyCommand command, CancellationTokenSource cancellation, CancellationToken stoppingToken)
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, cancellation.Token);
            var token = linkedCts.Token;
            var stopwatch = Stopwatch.StartNew();

            var status = CommandExecutionStatus.Completed;
            string? error = null;
            string? errorCode = null;
            // The last count seen, for a copy that did not complete.
            long rows = 0;
            long? estimatedRows = null;
            IReadOnlyList<string> skipped = [];
            IReadOnlyList<string> notes = [];
            var lastProgressMs = long.MinValue;

            try
            {
                token.ThrowIfCancellationRequested();

                // The target first, then the source: both are opened here, once, so a problem with either (a connection
                // that is gone, a host the guard refuses now) is the copy's outcome.
                await using var target = await _connector.OpenAsync(command.SessionId, command.TargetConnectionId, command.TargetDatabase, token);
                await using var source = await _connector.OpenAsync(command.SessionId, command.SourceConnectionId, command.SourceDatabase, token);

                var spec = new TableCopySpec
                {
                    SourceSchema = command.SourceSchema,
                    SourceTable = command.SourceTable,
                    TargetSchema = command.TargetSchema,
                    TargetTable = command.TargetTable,
                    Mode = command.Mode
                };

                // Within one server type its own copy, which keeps more than the types that all of them share.
                var result = source.ServerType == target.ServerType
                    ? await target.TableCopy.CopyFrom(source, spec, OnStartedAsync, OnProgressAsync, token)
                    : await TableCopyAcrossTypes.CopyAsync(source, target, spec, OnStartedAsync, OnProgressAsync, token);

                rows = result.RowsCopied;
                skipped = result.SkippedColumns;
                notes = result.Notes;
            }
            catch (ChangesKeptException ex)
            {
                // Before Cancelled, which tells the user that nothing was written.
                _logger.LogWarning("Table copy {CopyId} failed, and what it wrote may have stayed: {Error}", command.CopyId, LoggedError.Summary(ex));
                status = CommandExecutionStatus.Failed;
                error = ex.Message;
                errorCode = OutcomeUnknown;
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                // The token decides, not the exception: once it is cancelled, whatever the driver throws (OperationCanceledException,
                // or its own error for a cancelled command, see IDatabaseErrorDescriber.IsCancellation) ends the run as Cancelled.
                // The exception alone can't tell a Stop from a statement timeout.
                status = CommandExecutionStatus.Cancelled;
            }
            catch (Exception ex) when (ex is DbException or NotConnectedException or ConnectionNotAllowedException
                or InvalidScriptException or DatabaseObjectNotFoundException or FeatureNotAvailableException)
            {
                // A mistake in the request (no such table, no common column), a database that refused (a type that is
                // missing, a value that doesn't fit, rights), a connection that is gone, a host the guard now refuses or
                // a feature or a pair of server types that isn't there (the UI doesn't offer it): expected, not a server fault.
                _logger.LogWarning("Table copy {CopyId} failed: {Error}", command.CopyId, LoggedError.Summary(ex));
                status = CommandExecutionStatus.Failed;
                // The value is for the user, not for the log above.
                error = ex is TransferValueException value ? value.MessageWithValue : _errorDescriber?.Describe(ex) ?? ex.Message;
                // The browser says so, instead of only showing the message.
                if (ex is NotConnectedException)
                {
                    errorCode = NotConnectedException.Code;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError("Table copy {CopyId} failed unexpectedly: {Error}", command.CopyId, LoggedError.Details(ex));
                status = CommandExecutionStatus.Failed;
                error = ex.Message;
            }
            finally
            {
                _registry.Complete(command.SessionId, command.CopyId, cancellation);
            }

            // Nothing was written unless the copy completed, so the columns that were not copied matter only then.
            await _notifier.SendFinished(new TableCopyFinishedDto
            {
                CopyId = command.CopyId,
                Status = status,
                RowsCopied = rows,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                SkippedColumns = status == CommandExecutionStatus.Completed ? skipped : [],
                Notes = notes,
                Error = error,
                ErrorCode = errorCode
            }, command.SessionId);

            async Task OnStartedAsync(TableCopyStarted started)
            {
                estimatedRows = started.EstimatedRows;
                skipped = started.SkippedColumns;
                // The first progress, with no rows yet, so the dialog can switch from "starting" to "running".
                lastProgressMs = stopwatch.ElapsedMilliseconds;
                await SendProgressSafelyAsync(command, 0, estimatedRows, lastProgressMs);
            }

            async Task OnProgressAsync(long copied)
            {
                rows = copied;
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
