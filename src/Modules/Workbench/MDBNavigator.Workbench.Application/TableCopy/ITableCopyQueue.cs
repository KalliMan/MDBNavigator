using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;
using MDBNavigator.Workbench.Application.TableCopy.StartTableCopyBatch;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    // A job that waits for a worker: the handle that cancels it is already in the registry.
    public abstract record QueuedCopy(CancellationTokenSource Cancellation);

    public sealed record QueuedTableCopy(StartTableCopyCommand Command, CancellationTokenSource Cancellation) : QueuedCopy(Cancellation);

    // Many tables, but one job: it takes one worker until it ends.
    public sealed record QueuedTableCopyBatch(StartTableCopyBatchCommand Command, CancellationTokenSource Cancellation) : QueuedCopy(Cancellation);

    // Copies have their own queue and workers, apart from the query runs', so a long copy never takes a query worker.
    public interface ITableCopyQueue
    {
        void Enqueue(QueuedCopy copy);

        // Waits until a copy is available.
        Task<QueuedCopy> DequeueAsync(CancellationToken cancellationToken);
    }
}
