using MDBNavigator.Workbench.Application.TableCopy.StartTableCopy;

namespace MDBNavigator.Workbench.Application.TableCopy
{
    // A copy that waits for a worker: what to copy, and the handle that cancels it (already in the registry).
    public sealed record QueuedTableCopy(StartTableCopyCommand Command, CancellationTokenSource Cancellation);

    // Copies have their own queue and workers, apart from the query runs', so a long copy never takes a query worker.
    public interface ITableCopyQueue
    {
        void Enqueue(QueuedTableCopy copy);

        // Waits until a copy is available.
        Task<QueuedTableCopy> DequeueAsync(CancellationToken cancellationToken);
    }
}
