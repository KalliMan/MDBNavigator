using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;
using Microsoft.Extensions.Logging;
using System.Data.Common;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    // One table's copy without its place in the registry and its messages: opens both databases, copies, and turns whatever goes
    // wrong into an outcome. Used for a copy of one table and for each table of a batch.
    public class TableCopyRunner
    {
        // TableCopyFinishedDto.ErrorCode: "nothing was written" can't be said.
        private const string OutcomeUnknown = "OutcomeUnknown";

        private readonly IDatabaseConnector _connector;
        private readonly ILogger<TableCopyRunner> _logger;
        private readonly IDatabaseErrorDescriber? _errorDescriber;

        public TableCopyRunner(IDatabaseConnector connector, ILogger<TableCopyRunner> logger, IDatabaseErrorDescriber? errorDescriber = null)
        {
            _connector = connector;
            _logger = logger;
            _errorDescriber = errorDescriber;
        }

        // Never throws. token: Stop, a disconnect, or the application shutting down.
        public Task<TableCopyOutcome> RunAsync(StartTableCopyCommand command,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken token)
            => RunAsync(command, onStarted, onProgress, () => false, token);

        // Runs the copy up to where its rows would begin, and undoes it. Completed: nothing speaks against it but perhaps the rows.
        // Every copier and transfer writer calls onStarted after its checks and before its first row, and undoes everything when it
        // throws (ITableCopier). Only for Append: with Create, MySQL would already have made a table.
        public Task<TableCopyOutcome> CheckAsync(StartTableCopyCommand command, CancellationToken token)
        {
            if (command.Mode != TableCopyMode.Append)
            {
                throw new ArgumentException("Only a copy into an existing table can be checked.", nameof(command));
            }

            var isChecked = false;
            return RunAsync(command, _ =>
            {
                isChecked = true;
                throw new OperationCanceledException("The copy was only checked.");
            }, _ => Task.CompletedTask, () => isChecked, token);
        }

        // isChecked: whether a rehearsal (CheckAsync) got to the rows.
        private async Task<TableCopyOutcome> RunAsync(StartTableCopyCommand command,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, Func<bool> isChecked, CancellationToken token)
        {
            // The last count seen, for a copy that did not complete.
            long rows = 0;
            IReadOnlyList<string> skipped = [];
            var opened = false;

            try
            {
                token.ThrowIfCancellationRequested();

                // The target first, then the source: both are opened here, once, so a problem with either (a connection
                // that is gone, a host the guard refuses now) is the copy's outcome.
                await using var target = await _connector.OpenAsync(command.SessionId, command.TargetConnectionId, command.TargetDatabase, token);
                await using var source = await _connector.OpenAsync(command.SessionId, command.SourceConnectionId, command.SourceDatabase, token);
                opened = true;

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

                return new TableCopyOutcome
                {
                    Status = CommandExecutionStatus.Completed,
                    RowsCopied = result.RowsCopied,
                    SkippedColumns = result.SkippedColumns,
                    Notes = result.Notes
                };
            }
            // By the flag and not by the exception's type, which a provider may wrap.
            catch (Exception) when (isChecked())
            {
                return new TableCopyOutcome { Status = CommandExecutionStatus.Completed, SkippedColumns = skipped };
            }
            catch (ChangesKeptException ex)
            {
                // Before Cancelled, which tells the user that nothing was written.
                _logger.LogWarning("Table copy {CopyId} failed, and what it wrote may have stayed: {Error}", command.CopyId, LoggedError.Summary(ex));
                return Failed(ex.Message, OutcomeUnknown);
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                // The token decides, not the exception: once it is cancelled, whatever the driver throws (OperationCanceledException,
                // or its own error for a cancelled command, see IDatabaseErrorDescriber.IsCancellation) ends the run as Cancelled.
                // The exception alone can't tell a Stop from a statement timeout.
                return new TableCopyOutcome { Status = CommandExecutionStatus.Cancelled, RowsCopied = rows, SkippedColumns = skipped };
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                _logger.LogWarning("Table copy {CopyId} failed: {Error}", command.CopyId, LoggedError.Summary(ex));
                // The value is for the user, not for the log above.
                var error = ex is TransferValueException value ? value.MessageWithValue : _errorDescriber?.Describe(ex) ?? ex.Message;
                // The browser says so, instead of only showing the message.
                return Failed(error, ex is NotConnectedException ? NotConnectedException.Code : null);
            }
            catch (Exception ex)
            {
                _logger.LogError("Table copy {CopyId} failed unexpectedly: {Error}", command.CopyId, LoggedError.Details(ex));
                return Failed(ex.Message, null);
            }

            Task OnStartedAsync(TableCopyStarted started)
            {
                skipped = started.SkippedColumns;
                return onStarted(started);
            }

            Task OnProgressAsync(long copied)
            {
                rows = copied;
                return onProgress(copied);
            }

            TableCopyOutcome Failed(string error, string? errorCode) => new()
            {
                Status = CommandExecutionStatus.Failed,
                RowsCopied = rows,
                SkippedColumns = skipped,
                Error = error,
                ErrorCode = errorCode,
                CouldNotOpen = !opened
            };
        }

        // What a user's request or a database can cause, and no fault of the app: a mistake in the request (no such table, no
        // common column), a database that refused (a type that is missing, a value that doesn't fit, rights), a connection that
        // is gone, a host the guard now refuses or a feature or a pair of server types that isn't there (the UI doesn't offer it).
        public static bool IsExpected(Exception ex)
            => ex is DbException or NotConnectedException or ConnectionNotAllowedException
                or InvalidScriptException or DatabaseObjectNotFoundException or FeatureNotAvailableException;
    }

    public sealed record TableCopyOutcome
    {
        public required CommandExecutionStatus Status { get; init; }
        // The last count seen, for a copy that did not complete.
        public long RowsCopied { get; init; }
        public IReadOnlyList<string> SkippedColumns { get; init; } = [];
        public IReadOnlyList<string> Notes { get; init; } = [];
        public string? Error { get; init; }
        public string? ErrorCode { get; init; }
        // Failed before both databases were open.
        public bool CouldNotOpen { get; init; }
    }
}
