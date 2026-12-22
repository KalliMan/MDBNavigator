using System.Net;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // Stands between the app and a MySQL or MariaDB server and, once a connection has sent more than a set number of bytes, stops
    // reading what the app sends on it, without closing anything: what a server (or something in between) does that has given
    // up on a statement but not on the connection. The app's write then waits until the buffers on the way are full, and from
    // then on for ever. Other connections, which Stop opens, pass as they are.
    internal sealed class MySqlStallingProxy : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource _stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<TcpClient> _open = [];
        private readonly string _host;
        private readonly int _port;
        private readonly long _limit;

        public MySqlStallingProxy(string host, int port, long limit)
        {
            _host = host;
            _port = port;
            _limit = limit;
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        // Ends when a connection has stopped being read.
        public Task Stalled => _stalled.Task;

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
                    _ = ServeAsync(await _listener.AcceptTcpClientAsync());
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // Stopped.
            }
        }

        private async Task ServeAsync(TcpClient app)
        {
            var server = new TcpClient();
            lock (_open)
            {
                _open.Add(app);
                _open.Add(server);
            }
            try
            {
                await server.ConnectAsync(_host, _port);
                // Small buffers, so that the app's write waits after a few hundred KB, not after many MB.
                app.ReceiveBufferSize = 8 * 1024;
                app.NoDelay = server.NoDelay = true;
                await Task.WhenAny(
                    PumpAsync(app.GetStream(), server.GetStream(), fromApp: true),
                    PumpAsync(server.GetStream(), app.GetStream(), fromApp: false));
            }
            catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException)
            {
                // One side closed.
            }
        }

        private async Task PumpAsync(NetworkStream from, NetworkStream to, bool fromApp)
        {
            var buffer = new byte[8 * 1024];
            long sent = 0;
            try
            {
                while (await from.ReadAsync(buffer) is > 0 and var count)
                {
                    await to.WriteAsync(buffer.AsMemory(0, count));
                    sent += count;
                    if (fromApp && sent > _limit)
                    {
                        _stalled.TrySetResult();
                        // Never reads again, and never closes: only Dispose does.
                        await Task.Delay(Timeout.Infinite);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The other side closed.
            }
        }
    }
}
