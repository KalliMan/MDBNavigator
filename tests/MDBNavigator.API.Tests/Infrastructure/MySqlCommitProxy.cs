using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // Stands between the app and a MySQL or MariaDB server until the app sends COMMIT, or another statement: that still reaches the
    // server, its answer never reaches the app. Either the connection closes (a server or a network that went away) or it stays open and silent, and with
    // it every other connection through here (the driver's KILL QUERY). It reads the statements, so only for connections without TLS.
    internal sealed class MySqlCommitProxy : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _open = [];
        private readonly string _host;
        private readonly int _port;
        private readonly bool _close;
        private readonly string _statement;
        private volatile bool _committed;

        public MySqlCommitProxy(string host, int port, bool close, string statement = "COMMIT")
        {
            _host = host;
            _port = port;
            _close = close;
            _statement = statement;
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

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
                app.NoDelay = server.NoDelay = true;
                await Task.WhenAll(FromAppAsync(app, server), FromServerAsync(app, server));
            }
            catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // One side closed.
            }
        }

        private async Task FromAppAsync(TcpClient app, TcpClient server)
        {
            var buffer = new byte[8 * 1024];
            while (await app.GetStream().ReadAsync(buffer) is > 0 and var count)
            {
                if (_committed)
                {
                    continue;
                }
                // Before the server can answer it.
                _committed = Encoding.ASCII.GetString(buffer, 0, count).Contains(_statement, StringComparison.Ordinal);
                await server.GetStream().WriteAsync(buffer.AsMemory(0, count));
            }
        }

        private async Task FromServerAsync(TcpClient app, TcpClient server)
        {
            var buffer = new byte[8 * 1024];
            while (await server.GetStream().ReadAsync(buffer) is > 0 and var count)
            {
                if (!_committed)
                {
                    await app.GetStream().WriteAsync(buffer.AsMemory(0, count));
                }
                else if (_close)
                {
                    // The answer to the statement: the server has done it.
                    app.Close();
                    return;
                }
            }
        }
    }
}
