using System.Net;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // Stands between the app and a server, and breaks every connection at a chosen moment: at the n-th piece of data the app
    // sends after Arm. With deliver the server still gets that piece and answers it, but the app never sees the answer.
    // Or, after Stall, it keeps every connection open and passes nothing on any more.
    internal sealed class TcpProxy : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly string _host;
        private readonly int _port;
        private readonly CancellationTokenSource _end = new();
        private readonly Task _accepting;
        private int _piecesLeft = int.MaxValue;
        private bool _deliver;
        private volatile bool _isStalled;
        private int _piecesToStall = int.MaxValue;

        public TcpProxy(string host, int port)
        {
            _host = host;
            _port = port;
            _listener.Start();
            _accepting = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        // Whether the moment has come.
        public bool HasBroken { get; private set; }

        public void Arm(int pieces, bool deliver)
        {
            _deliver = deliver;
            Volatile.Write(ref _piecesLeft, pieces);
        }

        public void Stall() => _isStalled = true;

        // Stalls only after the app has sent this many more pieces, which still get through and are answered.
        public void StallAfter(int pieces) => Volatile.Write(ref _piecesToStall, pieces);

        // How long a new connection waits before it gets through.
        public TimeSpan WaitBeforeConnecting { get; set; }

        public async ValueTask DisposeAsync()
        {
            await _end.CancelAsync();
            _listener.Stop();
            await _accepting;
            _end.Dispose();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    _ = ServeAsync(await _listener.AcceptTcpClientAsync(_end.Token));
                }
            }
            catch (Exception)
            {
                // Disposed.
            }
        }

        private async Task ServeAsync(TcpClient app)
        {
            using var server = new TcpClient { NoDelay = true };
            using (app)
            {
                try
                {
                    app.NoDelay = true;
                    await Task.Delay(WaitBeforeConnecting, _end.Token);
                    await server.ConnectAsync(_host, _port, _end.Token);
                    using var broken = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
                    var answers = AnswersAsync(server.GetStream(), app.GetStream(), broken);
                    await RequestsAsync(app.GetStream(), server.GetStream(), broken);
                    await answers;
                }
                catch (Exception)
                {
                    // One of the two sides closed its connection, or the break: both are closed now.
                }
                // At once, without a goodbye, as a broken network does it.
                app.Client.LingerState = new LingerOption(true, 0);
            }
        }

        private volatile bool _isLast;

        private async Task RequestsAsync(NetworkStream app, NetworkStream server, CancellationTokenSource broken)
        {
            var buffer = new byte[64 * 1024];
            while (await app.ReadAsync(buffer, broken.Token) is > 0 and var count)
            {
                if (_isStalled || Interlocked.Decrement(ref _piecesToStall) < 0)
                {
                    await Task.Delay(Timeout.Infinite, broken.Token);
                }
                if (Interlocked.Decrement(ref _piecesLeft) <= 0)
                {
                    HasBroken = true;
                    if (_deliver)
                    {
                        _isLast = true;
                        await server.WriteAsync(buffer.AsMemory(0, count), broken.Token);
                        // Until the answer has come (AnswersAsync ends this), or there is none: the middle of a bulk insert.
                        await Task.Delay(300, broken.Token);
                    }
                    await broken.CancelAsync();
                    return;
                }
                await server.WriteAsync(buffer.AsMemory(0, count), broken.Token);
            }
            await broken.CancelAsync();
        }

        private async Task AnswersAsync(NetworkStream server, NetworkStream app, CancellationTokenSource broken)
        {
            var buffer = new byte[64 * 1024];
            while (await server.ReadAsync(buffer, broken.Token) is > 0 and var count)
            {
                if (_isLast)
                {
                    break;
                }
                await app.WriteAsync(buffer.AsMemory(0, count), broken.Token);
            }
            await broken.CancelAsync();
        }
    }
}
