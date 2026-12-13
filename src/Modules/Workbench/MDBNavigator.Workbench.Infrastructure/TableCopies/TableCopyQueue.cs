using MDBNavigator.Workbench.Application.TableCopy;
using System.Threading.Channels;

namespace MDBNavigator.Workbench.Infrastructure.TableCopies
{
    public class TableCopyQueue : ITableCopyQueue
    {
        private readonly Channel<QueuedTableCopy> _channel =
            Channel.CreateUnbounded<QueuedTableCopy>(new UnboundedChannelOptions { SingleReader = false });

        public void Enqueue(QueuedTableCopy copy)
        {
            ArgumentNullException.ThrowIfNull(copy);
            _channel.Writer.TryWrite(copy);
        }

        public async Task<QueuedTableCopy> DequeueAsync(CancellationToken cancellationToken)
            => await _channel.Reader.ReadAsync(cancellationToken);
    }
}
