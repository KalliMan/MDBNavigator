using MDBNavigator.Connections.Contracts;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopyBatch;
using Microsoft.Extensions.Logging;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    // Places: in which order to copy; empty when nothing may be copied. RefusedPlace and Refusal: the table whose check ended it.
    public sealed record BatchPreparation(
        IReadOnlyList<int> Places,
        BatchOldRows? OldRows,
        string? Error = null, string? ErrorCode = null,
        int? RefusedPlace = null, TableCopyOutcome? Refusal = null);

    // What a batch does before it copies the first table: the order that the target's foreign keys need, and for a Replace all the
    // checks and then the deletion of the old rows. Nothing is deleted before every check has passed, and only in one transaction.
    public class TableCopyBatchPreparation
    {
        private const string NothingDeleted = "Nothing was deleted.";

        private readonly IDatabaseConnector _connector;
        private readonly TableCopyRunner _runner;
        private readonly ILogger<TableCopyBatchPreparation> _logger;
        private readonly IDatabaseErrorDescriber? _errorDescriber;

        public TableCopyBatchPreparation(IDatabaseConnector connector, TableCopyRunner runner, ILogger<TableCopyBatchPreparation> logger,
            IDatabaseErrorDescriber? errorDescriber = null)
        {
            _connector = connector;
            _runner = runner;
            _logger = logger;
            _errorDescriber = errorDescriber;
        }

        // Never throws. onStep: which step it is at, and the table's place.
        public async Task<BatchPreparation> RunAsync(StartTableCopyBatchCommand command, Func<BatchStep, int, Task> onStep, CancellationToken token)
        {
            // In the request's order, and without a connection.
            if (command.Mode == BatchCopyMode.Create)
            {
                return new BatchPreparation(Enumerable.Range(0, command.Tables.Count).ToList(), null);
            }

            var isReplace = command.Mode == BatchCopyMode.Replace;
            BatchOldRows? oldRows = isReplace ? BatchOldRows.Kept : null;
            var isDeleted = false;
            TableCopyOrder? order = null;

            try
            {
                token.ThrowIfCancellationRequested();

                await using (var target = await OpenTargetAsync(command, token))
                {
                    order = TableCopyOrder.Of(command.TargetSchema, command.Tables,
                        await target.TableSets.ReadKeys(command.TargetSchema, command.Tables, token));
                }
                if (!isReplace)
                {
                    return new BatchPreparation(order.Places, null);
                }
                if (ReplaceRefusal.Of(order) is { } refusal)
                {
                    return new BatchPreparation([], oldRows, $"{refusal} {NothingDeleted}");
                }

                // Every copy is rehearsed: what only the rows can tell is all that may still speak against it afterwards.
                foreach (var place in order.Places)
                {
                    token.ThrowIfCancellationRequested();
                    await onStep(BatchStep.Checking, place);
                    var table = command.Tables[place];
                    var outcome = await _runner.CheckAsync(new StartTableCopyCommand(command.SessionId, command.CopyId,
                        command.SourceConnectionId, command.SourceDatabase, command.SourceSchema, table,
                        command.TargetConnectionId, command.TargetDatabase, command.TargetSchema, table,
                        TableCopyMode.Append), token);
                    // CheckAsync says Completed also when Stop came in the moment it got to the rows.
                    token.ThrowIfCancellationRequested();
                    if (outcome.Status != CommandExecutionStatus.Completed)
                    {
                        return new BatchPreparation([], oldRows, $"The rows of {table} can't be replaced, so nothing was deleted.",
                            RefusedPlace: place, Refusal: outcome);
                    }
                }

                await onStep(BatchStep.Emptying, 0);
                await using (var target = await OpenTargetAsync(command, token))
                {
                    // The last look before the rows go.
                    token.ThrowIfCancellationRequested();
                    // Emptied the other way round: the tables that refer to others first.
                    await target.TableSets.Empty(command.TargetSchema, order.Places.Reverse().Select(place => command.Tables[place]).ToList(), token);
                    isDeleted = true;
                }
                return new BatchPreparation(order.Places, BatchOldRows.Deleted);
            }
            // Only closing the connection can fail now, and the rows are gone all the same.
            catch (Exception ex) when (isDeleted)
            {
                _logger.LogWarning("Table copy batch {CopyId} could not close the target after the deletion: {Error}", command.CopyId, LoggedError.Summary(ex));
                return new BatchPreparation(order!.Places, BatchOldRows.Deleted);
            }
            // In the order of TableCopyRunner's catches.
            catch (ChangesKeptException ex)
            {
                _logger.LogWarning("Table copy batch {CopyId} failed, and the old rows may be gone: {Error}", command.CopyId, LoggedError.Summary(ex));
                return new BatchPreparation([], isReplace ? BatchOldRows.Unknown : null, ex.Message, "OutcomeUnknown");
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                return new BatchPreparation([], oldRows);
            }
            catch (Exception ex) when (TableCopyRunner.IsExpected(ex))
            {
                _logger.LogWarning("Table copy batch {CopyId} failed before its first table: {Error}", command.CopyId, LoggedError.Summary(ex));
                var error = _errorDescriber?.Describe(ex) ?? ex.Message;
                return ex is NotConnectedException
                    ? new BatchPreparation([], oldRows, error, NotConnectedException.Code)
                    : new BatchPreparation([], oldRows, AsBatchError(error, isReplace));
            }
            catch (Exception ex)
            {
                _logger.LogError("Table copy batch {CopyId} failed unexpectedly before its first table: {Error}", command.CopyId, LoggedError.Details(ex));
                return new BatchPreparation([], oldRows, AsBatchError(ex.Message, isReplace));
            }
        }

        private Task<IDatabaseClient> OpenTargetAsync(StartTableCopyBatchCommand command, CancellationToken token)
            => _connector.OpenAsync(command.SessionId, command.TargetConnectionId, command.TargetDatabase, token);

        // A database's message as a sentence, and what the user wants to know next.
        private static string AsBatchError(string error, bool isReplace)
        {
            var text = error.TrimEnd();
            if (text.Length > 0 && text[^1] is not ('.' or '!' or '?'))
            {
                text += ".";
            }
            return !isReplace || text.EndsWith(NothingDeleted, StringComparison.Ordinal) ? text : $"{text} {NothingDeleted}";
        }
    }
}
