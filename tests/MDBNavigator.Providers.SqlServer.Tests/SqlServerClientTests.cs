using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.SqlClient;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The connection rules that need no server: the connection string, the managed-networking switch and the address loop.
    public class SqlServerClientTests
    {
        // Documentation addresses (RFC 5737): nothing is ever sent to them; the address-loop tests use fakes.
        private static readonly IPAddress A = IPAddress.Parse("192.0.2.1");
        private static readonly IPAddress B = IPAddress.Parse("192.0.2.2");
        private static readonly IPAddress C = IPAddress.Parse("192.0.2.3");

        private static ConnectionSettings Settings(int port = 1433, string password = "secret") => new()
        {
            ServerType = ServerType.MSSQLServer,
            ServerName = "db.example.test",
            Port = port,
            UserName = "app_user",
            Password = password
        };

        private static SqlConnectionStringBuilder Parse(string connectionString) => new(connectionString);

        [Fact]
        public void The_connection_is_encrypted_without_checking_the_certificate()
        {
            var builder = Parse(SqlServerClient.ConnectionString(Settings(), A, "smoke"));

            Assert.Equal(SqlConnectionEncryptOption.Mandatory, builder.Encrypt);
            Assert.True(builder.TrustServerCertificate);
        }

        [Fact]
        public void The_connection_names_the_app_and_pools_without_MARS()
        {
            var builder = Parse(SqlServerClient.ConnectionString(Settings(), A, "smoke"));

            Assert.Equal("MDBNavigator", builder.ApplicationName);
            // Not this machine's name.
            Assert.Equal("MDBNavigator", builder.WorkstationID);
            Assert.True(builder.Pooling);
            Assert.False(builder.MultipleActiveResultSets);
            Assert.Equal(PoolBlockingPeriod.NeverBlock, builder.PoolBlockingPeriod);
            Assert.Equal(0, builder.ConnectRetryCount);
            Assert.Equal("app_user", builder.UserID);
        }

        [Theory]
        [InlineData("127.0.0.1", 14339, "tcp:127.0.0.1,14339")]
        [InlineData("::1", 14339, "tcp:[::1],14339")]
        [InlineData("10.0.0.5", 0, "tcp:10.0.0.5,1433")]
        public void The_data_source_is_the_address_and_port(string address, int port, string expected)
        {
            var builder = Parse(SqlServerClient.ConnectionString(Settings(port), IPAddress.Parse(address), null));

            Assert.Equal(expected, builder.DataSource);
        }

        [Theory]
        [InlineData(null, "")]
        [InlineData("", "")]
        [InlineData("smoke", "smoke")]
        public void The_database_is_named_only_when_given(string? database, string expected)
        {
            var builder = Parse(SqlServerClient.ConnectionString(Settings(), A, database));

            Assert.Equal(expected, builder.InitialCatalog);
        }

        [Fact]
        public void A_password_with_separators_survives()
        {
            var builder = Parse(SqlServerClient.ConnectionString(Settings(password: "p;w'd\"=x{}"), A, null));

            Assert.Equal("p;w'd\"=x{}", builder.Password);
        }

        [Fact]
        public void The_server_name_is_never_used()
        {
            Assert.DoesNotContain("db.example.test", SqlServerClient.ConnectionString(Settings(), A, "smoke"));
        }

        [Fact]
        public void SqlClient_uses_its_managed_network_code()
        {
            RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);

            Assert.True(AppContext.TryGetSwitch(SqlServerClient.ManagedNetworkingSwitch, out var on));
            Assert.True(on);
        }

        [Fact]
        public void A_network_failure_is_one_of_the_connection_itself()
        {
            Assert.True(SqlServerClient.IsNetworkFailure(new Win32Exception(258)));
            Assert.True(SqlServerClient.IsNetworkFailure(new SocketException(10061)));
            Assert.False(SqlServerClient.IsNetworkFailure(null));
            Assert.False(SqlServerClient.IsNetworkFailure(new InvalidOperationException()));
        }

        // The address loop, with fakes for the check, the open and the failure test. asked and opened record what was called.
        private static async Task<(string Result, List<IPAddress> Asked, List<IPAddress> Opened)> Run(
            IPAddress[] addresses, IPAddress[] accepting, Func<IPAddress, Exception?>? failure = null)
        {
            var asked = new List<IPAddress>();
            var opened = new List<IPAddress>();

            var result = await SqlServerClient.OpenFirstAsync<string>(
                addresses,
                (address, _) =>
                {
                    asked.Add(address);
                    return Task.FromResult(accepting.Contains(address));
                },
                (address, _) =>
                {
                    opened.Add(address);
                    var error = failure?.Invoke(address);
                    return error is null ? Task.FromResult(address.ToString()) : Task.FromException<string>(error);
                },
                ex => ex is IOException,
                CancellationToken.None);

            return (result, asked, opened);
        }

        [Fact]
        public async Task The_first_address_that_accepts_is_opened()
        {
            var (result, asked, opened) = await Run([A, B, C], accepting: [B]);

            Assert.Equal("192.0.2.2", result);
            Assert.Equal([B], opened);
            Assert.Equal([A, B], asked);
        }

        [Fact]
        public async Task The_last_address_is_opened_without_the_check()
        {
            var (result, asked, _) = await Run([A, B], accepting: []);

            Assert.Equal("192.0.2.2", result);
            Assert.Equal([A], asked);
        }

        [Fact]
        public async Task A_single_address_is_opened_without_the_check()
        {
            var (result, asked, _) = await Run([A], accepting: []);

            Assert.Equal("192.0.2.1", result);
            Assert.Empty(asked);
        }

        [Fact]
        public async Task An_answer_from_the_server_is_not_retried()
        {
            var opened = new List<IPAddress>();

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SqlServerClient.OpenFirstAsync<string>(
                [A, B],
                (_, _) => Task.FromResult(true),
                (address, _) =>
                {
                    opened.Add(address);
                    return Task.FromException<string>(new InvalidOperationException("Login failed"));
                },
                e => e is IOException,
                CancellationToken.None));

            Assert.Equal("Login failed", ex.Message);
            Assert.Equal([A], opened);
        }

        [Fact]
        public async Task A_network_failure_moves_on_to_the_next_address()
        {
            var (result, _, _) = await Run([A, B], accepting: [A, B], failure: address => address.Equals(A) ? new IOException("refused") : null);

            Assert.Equal("192.0.2.2", result);
        }

        [Fact]
        public async Task The_last_address_keeps_its_own_error()
        {
            var ex = await Assert.ThrowsAsync<IOException>(() => Run([A, B], accepting: [], failure: address => new IOException("refused")));

            Assert.Equal("refused", ex.Message);
        }

        [Fact]
        public async Task A_cancelled_request_stops_the_check_instead_of_failing_it()
        {
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();

            // false would mean "this address is dead" and move on to the next one; the user's cancel must end the request.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => SqlServerClient.AcceptsTcpAsync(IPAddress.Loopback, 1, TimeSpan.FromSeconds(2), cancelled.Token));
        }

        [Fact]
        public async Task A_cancel_during_the_check_opens_nothing()
        {
            var opened = new List<IPAddress>();

            await Assert.ThrowsAsync<OperationCanceledException>(() => SqlServerClient.OpenFirstAsync<string>(
                [A, B],
                (_, _) => throw new OperationCanceledException(),
                (address, _) =>
                {
                    opened.Add(address);
                    return Task.FromResult(address.ToString());
                },
                e => e is IOException,
                CancellationToken.None));

            Assert.Empty(opened);
        }

        [Fact]
        public async Task A_listening_port_accepts_the_check()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;

                Assert.True(await SqlServerClient.AcceptsTcpAsync(IPAddress.Loopback, port, TimeSpan.FromSeconds(2), CancellationToken.None));
            }
            finally
            {
                listener.Stop();
            }
        }

        [Fact]
        public async Task A_closed_port_fails_the_check()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            var watch = Stopwatch.StartNew();
            var accepted = await SqlServerClient.AcceptsTcpAsync(IPAddress.Loopback, port, TimeSpan.FromSeconds(2), CancellationToken.None);
            watch.Stop();

            Assert.False(accepted);
            // Windows answers a refused loopback connect after about 2 seconds, so the timeout may be what ends it.
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"The check took {watch.Elapsed}.");
        }
    }
}
