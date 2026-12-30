using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.Queries;

namespace MDBNavigator.Workbench.Application.TableCopy.StartTableCopy
{
    // Both connections must be the session's own (the connector checks that when the worker opens them).
    public record StartTableCopyCommand(string SessionId, string CopyId,
        string SourceConnectionId, string SourceDatabase, string SourceSchema, string SourceTable,
        string TargetConnectionId, string TargetDatabase, string TargetSchema, string TargetTable,
        TableCopyMode Mode) : ICommand<CommandAcknowledgedDto>;

    public class StartTableCopyCommandHandler : ICommandHandler<StartTableCopyCommand, CommandAcknowledgedDto>
    {
        private readonly ITableCopyQueue _queue;
        private readonly ICommandExecutionRegistry _registry;
        private readonly QueryLimitOptions _limits;

        // No violation recorder: demo guests are refused before they get here.
        public StartTableCopyCommandHandler(ITableCopyQueue queue, ICommandExecutionRegistry registry, QueryLimitOptions limits)
        {
            _queue = queue;
            _registry = registry;
            _limits = limits;
        }

        public Task<CommandAcknowledgedDto> Handle(StartTableCopyCommand request, CancellationToken cancellationToken)
        {
            // Registered under both connections, so closing either one stops the copy, and before enqueueing, so the copy
            // can be stopped while it still waits for a worker. It counts as a running query for the user's limit.
            var maxRunning = _limits.MaxRunningQueriesPerUser;
            var cancellation = _registry.TryRegister(request.SessionId,
                new[] { request.SourceConnectionId, request.TargetConnectionId }.Distinct().ToList(), request.CopyId, maxRunning);
            if (cancellation is null)
            {
                if (_registry.EndingRuns(request.SessionId) > 0)
                {
                    throw new TooManyRequestsException(StoppedRuns.StillEnding);
                }
                throw new TooManyRequestsException(TooMany(maxRunning));
            }

            _queue.Enqueue(new QueuedTableCopy(request, cancellation));

            return Task.FromResult(new CommandAcknowledgedDto { Id = request.CopyId });
        }

        // A batch says the same.
        internal static string TooMany(int maxRunning) => maxRunning == 1
            ? "You already have a query or copy running. Wait for it to finish, or cancel it, then try again."
            : $"You already have {maxRunning} queries or copies running. Wait for one to finish, or cancel one, then try again.";
    }
}
