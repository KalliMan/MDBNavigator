using MDBNavigator.Workbench.Application.TableCopy;
using System.Threading.Channels;

namespace MDBNavigator.Workbench.Infrastructure.TableCopies
{
    public class TableCopyQueue : ITableCopyQueue
    {
        private readonly Channel<QueuedCopy> _channel =
            Channel.CreateUnbounded<QueuedCopy>(new UnboundedChannelOptions { SingleReader = false });

        public void Enqueue(QueuedCopy copy)
        {
            ArgumentNullException.ThrowIfNull(copy);
            _channel.Writer.TryWrite(copy);
        }

        public async Task<QueuedCopy> DequeueAsync(CancellationToken cancellationToken)
            => await _channel.Reader.ReadAsync(cancellationToken);
    }
}
