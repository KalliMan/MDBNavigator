using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.SharedKernel.Messaging;
using MDBNavigator.Workbench.Application.Queries;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;

namespace MDBNavigator.Workbench.Application.TableCopy.StartTableCopyBatch
{
    // Tables of one schema into tables of the same names, new or existing ones (Mode). Both connections must be the session's own (the connector checks
    // that when the worker opens them).
    public record StartTableCopyBatchCommand(string SessionId, string CopyId,
        string SourceConnectionId, string SourceDatabase, string SourceSchema,
        string TargetConnectionId, string TargetDatabase, string TargetSchema,
        IReadOnlyList<string> Tables, BatchCopyMode Mode = BatchCopyMode.Create) : ICommand<CommandAcknowledgedDto>;

    public class StartTableCopyBatchCommandHandler : ICommandHandler<StartTableCopyBatchCommand, CommandAcknowledgedDto>
    {
        private readonly ITableCopyQueue _queue;
        private readonly ICommandExecutionRegistry _registry;
        private readonly QueryLimitOptions _limits;

        // No violation recorder: demo guests are refused before they get here.
        public StartTableCopyBatchCommandHandler(ITableCopyQueue queue, ICommandExecutionRegistry registry, QueryLimitOptions limits)
        {
            _queue = queue;
            _registry = registry;
            _limits = limits;
        }

        public Task<CommandAcknowledgedDto> Handle(StartTableCopyBatchCommand request, CancellationToken cancellationToken)
        {
            // As for one table (StartTableCopyCommandHandler): under both connections, before enqueueing, and as one running query,
            // however many tables it has.
            var maxRunning = _limits.MaxRunningQueriesPerUser;
            var cancellation = _registry.TryRegister(request.SessionId,
                new[] { request.SourceConnectionId, request.TargetConnectionId }.Distinct().ToList(), request.CopyId, maxRunning);
            if (cancellation is null)
            {
                if (_registry.EndingRuns(request.SessionId) > 0)
                {
                    throw new TooManyRequestsException(StoppedRuns.StillEnding);
                }
                throw new TooManyRequestsException(StartTableCopyCommandHandler.TooMany(maxRunning));
            }

            _queue.Enqueue(new QueuedTableCopyBatch(request, cancellation));

            return Task.FromResult(new CommandAcknowledgedDto { Id = request.CopyId });
        }
    }
}
