using System.Net;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // Stands between MySqlQueryRunner and the server, for what happens while the app asks for a statement's warnings. From the
    // first SHOW WARNINGS on it holds back what that connection sends (the server never gets it), or cuts the connection.
    // Other connections, which Stop opens, pass as they are. Only for connections without TLS: it reads the text.
    internal sealed class MySqlWarningsProxy : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly string _host;
        private readonly int _port;
        private readonly bool _cut;

        public MySqlWarningsProxy(string host, int port, bool cut)
        {
            _host = host;
            _port = port;
            _cut = cut;
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        // Ends when the app has asked.
        public Task Asked => _asked.Task;

        public void Dispose() => _listener.Stop();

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

        private async Task ServeAsync(TcpClient client)
        {
            using var _ = client;
            using var server = new TcpClient();
            await server.ConnectAsync(_host, _port);
            client.NoDelay = server.NoDelay = true;
            // When one side closes, so does the other.
            await Task.WhenAny(
                PumpAsync(client.GetStream(), server.GetStream(), fromApp: true),
                PumpAsync(server.GetStream(), client.GetStream(), fromApp: false));
        }

        private async Task PumpAsync(NetworkStream from, NetworkStream to, bool fromApp)
        {
            var buffer = new byte[65536];
            var held = false;
            try
            {
                while (await from.ReadAsync(buffer) is > 0 and var count)
                {
                    // The driver writes a short command in one piece.
                    if (fromApp && buffer.AsSpan(0, count).IndexOf("SHOW WARNINGS"u8) >= 0)
                    {
                        _asked.TrySetResult();
                        if (_cut)
                        {
                            return;
                        }
                        held = true;
                    }
                    if (!held)
                    {
                        await to.WriteAsync(buffer.AsMemory(0, count));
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
