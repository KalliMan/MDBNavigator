using System.Net;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // Stands between the app and a MySQL or MariaDB server, and breaks one connection at the n-th piece of data that the app sends
    // after Arm. With deliver the server still gets that piece and does what it says, but the app never sees the answer. Unlike with
    // TcpProxy, connections made after the break work, unless staysBroken: what a copy does to clean up needs one.
    internal sealed class MySqlBreakingProxy : IDisposable
    {
        private readonly List<TcpClient> _open = [];
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly string _host;
        private readonly int _port;
        private readonly bool _deliver;
        private readonly bool _staysBroken;
        private int _piecesLeft = int.MaxValue;

        public MySqlBreakingProxy(string host, int port, bool deliver, bool staysBroken)
        {
            _host = host;
            _port = port;
            _deliver = deliver;
            _staysBroken = staysBroken;
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        // Where connections made after the break go, when that is another server: as behind an address with several.
        public (string Host, int Port)? Then { get; init; }

        // Whether the moment has come.
        public bool HasBroken { get; private set; }

        public void Arm(int pieces) => Volatile.Write(ref _piecesLeft, pieces);

        // With the connections that the pool of this address still has.
        public void Dispose()
        {
            _listener.Stop();
            lock (_open)
            {
                foreach (var client in _open)
                {
                    client.Dispose();
                }
            }
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var app = await _listener.AcceptTcpClientAsync();
                    if (HasBroken && _staysBroken)
                    {
                        app.Dispose();
                        continue;
                    }
                    _ = ServeAsync(app);
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // Stopped.
            }
        }

        private async Task ServeAsync(TcpClient app)
        {
            using var server = new TcpClient { NoDelay = true };
            lock (_open)
            {
                _open.Add(app);
            }
            using (app)
            {
                try
                {
                    app.NoDelay = true;
                    var (host, port) = HasBroken && Then is { } then ? then : (_host, _port);
                    await server.ConnectAsync(host, port);
                    // Set before the last piece is sent, so its answer is never passed on.
                    var isLast = false;
                    var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var answers = Task.Run(async () =>
                    {
                        var buffer = new byte[64 * 1024];
                        while (await server.GetStream().ReadAsync(buffer) is > 0 and var count && !Volatile.Read(ref isLast))
                        {
                            await app.GetStream().WriteAsync(buffer.AsMemory(0, count));
                        }
                        answered.TrySetResult();
                        app.Dispose();
                    });
                    var buffer = new byte[64 * 1024];
                    while (await app.GetStream().ReadAsync(buffer) is > 0 and var count)
                    {
                        if (!HasBroken && Interlocked.Decrement(ref _piecesLeft) <= 0)
                        {
                            HasBroken = true;
                            if (_deliver)
                            {
                                Volatile.Write(ref isLast, true);
                                await server.GetStream().WriteAsync(buffer.AsMemory(0, count));
                                // Until the answer has come, or there is none: the middle of a long statement.
                                await Task.WhenAny(answered.Task, Task.Delay(500));
                            }
                            return;
                        }
                        await server.GetStream().WriteAsync(buffer.AsMemory(0, count));
                    }
                }
                catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // One side closed.
                }
            }
        }
    }
}
