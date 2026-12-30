using MDBNavigator.SharedKernel.Errors;
using MDBNavigator.Workbench.Application.TableCopy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MDBNavigator.Workbench.Infrastructure.TableCopies
{
    public class TableCopyHostedService : BackgroundService
    {
        private readonly ITableCopyQueue _queue;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<TableCopyHostedService> _logger;

        public TableCopyHostedService(ITableCopyQueue queue, IServiceScopeFactory scopeFactory, ILogger<TableCopyHostedService> logger)
        {
            _queue = queue;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        // Their own workers, apart from the query runs': a copy can take very long, and must not hold a query worker.
        protected override Task ExecuteAsync(CancellationToken stoppingToken)
            => Task.WhenAll(Enumerable.Range(0, TableCopyLimits.MaxConcurrentCopies).Select(_ => RunWorkerAsync(stoppingToken)));

        private async Task RunWorkerAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                QueuedCopy copy;
                try
                {
                    copy = await _queue.DequeueAsync(stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                try
                {
                    // Each copy gets its own DI scope (scoped services such as the notifier), disposed afterwards.
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    switch (copy)
                    {
                        case QueuedTableCopy one:
                            await scope.ServiceProvider.GetRequiredService<TableCopyExecution>()
                                .RunAsync(one.Command, one.Cancellation, stoppingToken);
                            break;
                        case QueuedTableCopyBatch batch:
                            await scope.ServiceProvider.GetRequiredService<TableCopyBatchExecution>()
                                .RunAsync(batch.Command, batch.Cancellation, stoppingToken);
                            break;
                        default:
                            throw new InvalidOperationException($"No execution for {copy.GetType().Name}.");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError("A table copy failed outside its own error handling: {Error}", LoggedError.Details(ex));
                }
            }
        }
    }
}
