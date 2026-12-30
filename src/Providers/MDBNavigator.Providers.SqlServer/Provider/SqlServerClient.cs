using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.SqlClient;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;

namespace MDBNavigator.Providers.SqlServer
{
    // Owns the connection. The parts share it.
    public sealed class SqlServerClient : IDatabaseClient
    {
        // Sent to the server with every connection (APP_NAME(), program_name in sys.dm_exec_sessions), so a DBA can tell
        // this app's sessions from others.
        private const string ApplicationName = "MDBNavigator";

        // SQL Server's port when the settings name none (the connect validator asks for one, so only a safety net).
        private const int DefaultPort = 1433;

        // SqlClient's native network library for Windows is not shipped (its licence isn't permissive; see the .csproj).
        // Without this switch SqlClient on Windows would look for the DLL on the PATH and load whatever version some
        // other program left there; with it, SqlClient uses its managed network code, as it always does on Linux.
        internal const string ManagedNetworkingSwitch = "Switch.Microsoft.Data.SqlClient.UseManagedNetworkingOnWindows";

        // Runs before the first SqlConnection of the process exists: every connection is opened through this class.
        static SqlServerClient()
        {
            AppContext.SetSwitch(ManagedNetworkingSwitch, true);
        }

        private readonly SqlConnection _connection;
        private Task? _lastWork;

        private SqlServerClient(SqlConnection connection)
        {
            _connection = connection;
            Schema = new SqlServerSchemaReader(connection);
            Scripts = new SqlServerScriptGenerator(connection);
            Queries = new SqlServerQueryRunner(connection);
            Activity = new SqlServerActivityReader(connection);
            TableData = new SqlServerTableEditor(connection);
            TableCopy = new SqlServerTableCopier(this, connection);
            TableImport = new SqlServerTableImporter(connection);
            TransferReader = new SqlServerTransferReader(connection, DisposeAfter);
            TransferWriter = new SqlServerTransferWriter(this, connection);
            TableSets = new SqlServerTableSetWriter(connection);
            Conversion = new SqlServerObjectConverter(connection);
        }

        public string DataSource => _connection.DataSource;
        public ServerType ServerType => ServerType.MSSQLServer;
        public string ProductName => "Microsoft SQL Server";
        public ISchemaReader Schema { get; }
        public IScriptGenerator Scripts { get; }
        public IQueryRunner Queries { get; }
        public IActivityReader Activity { get; }
        public ITableEditor TableData { get; }
        public ITableCopier TableCopy { get; }
        public ITableImporter TableImport { get; }
        public ITableTransferReader TransferReader { get; }
        public ITableTransferWriter TransferWriter { get; }
        public ITableSetWriter TableSets { get; }
        public IObjectConverter Conversion { get; }

        // For SqlServerTableCopier, which reads from another client's connection.
        internal SqlConnection Connection => _connection;

        // The connection is still busy with work that nobody waits for any more (a stopped table copy that hasn't ended yet).
        internal void DisposeAfter(Task work) => _lastWork = work;

        // One address of the guard's list; settings.ServerName is never handed to SqlClient (see IDatabaseProvider).
        // TLS as the settings say (2.9): by default encrypted with the certificate not checked, so local and Docker servers
        // with their self-signed certificates connect (spec decision 4). When the certificate is checked, it is compared with
        // HostNameInCertificate: the address above is only where to connect, and a certificate is for a name.
        // No MARS: one command at a time, as Npgsql.
        // NeverBlock: SqlClient's default blocks a pool for seconds after a failed open and answers with the cached error,
        // so a connect right after starting the server would still fail; Npgsql has no such period.
        // ConnectRetryCount 0: SqlClient's default retries some failed logins after 10 seconds (a database the login can't
        // open took 10 s instead of 11 ms). Every request opens its own connection and closes it at the end, as with
        // Npgsql, which has no such retry: a failure goes to the user at once.
        internal static string ConnectionString(ConnectionSettings settings, IPAddress address, string? databaseName)
        {
            var host = address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();
            var encryption = settings.EffectiveEncryption;
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = $"tcp:{host},{PortOf(settings)}",
                UserID = settings.UserName,
                Password = settings.Password,
                Encrypt = encryption.Mode == EncryptionMode.Strict ? SqlConnectionEncryptOption.Strict : SqlConnectionEncryptOption.Mandatory,
                TrustServerCertificate = encryption.TrustServerCertificate,
                ApplicationName = ApplicationName,
                // SqlClient would send this machine's name (the VPS host name or the container id) in every login, where the
                // server shows it as HOST_NAME(); the app's own name tells a DBA what they need and gives the host away to nobody.
                WorkstationID = ApplicationName,
                Pooling = true,
                MultipleActiveResultSets = false,
                PoolBlockingPeriod = PoolBlockingPeriod.NeverBlock,
                ConnectRetryCount = 0,
            };
            // Without it, the login's default database (usually master).
            if (!string.IsNullOrEmpty(databaseName)) builder.InitialCatalog = databaseName;
            if (encryption.ChecksCertificate)
            {
                builder.HostNameInCertificate = encryption.HostNameInCertificate ?? ConnectionEncryption.CertificateNameOf(settings.ServerName);
            }
            return builder.ConnectionString;
        }

        private static int PortOf(ConnectionSettings settings) => settings.Port > 0 ? settings.Port : DefaultPort;

        // How long the TCP check of an address may take before the address is skipped.
        private static readonly TimeSpan AddressCheckTimeout = TimeSpan.FromSeconds(2);

        // Whether SqlClient's error says the connection itself failed (refused, unreachable, timed out: an inner
        // Win32Exception or SocketException), rather than the server answering. A server-sent error, even a fatal one
        // (class 20 or more), has no such inner exception.
        internal static bool IsNetworkFailure(Exception? innerException) => innerException is Win32Exception or SocketException;

        // Whether something accepts a TCP connection at the address and port within the timeout. The connection is closed
        // at once, before SQL Server's own handshake.
        internal static async Task<bool> AcceptsTcpAsync(IPAddress address, int port, TimeSpan timeout, CancellationToken ct)
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutSource.CancelAfter(timeout);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), timeoutSource.Token);
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;
            }
        }

        // The addresses in order. Each but the last is checked first (accepts) and skipped when the check fails; the last is
        // always opened, so its own error reaches the user. After a failed open, the next address is tried only when
        // isNetworkFailure says the connection itself failed, never after the server answered (a wrong password isn't
        // retried). open disposes what it opened when it throws. Apart from SqlClient, so the unit tests can drive it.
        internal static async Task<T> OpenFirstAsync<T>(
            IReadOnlyList<IPAddress> addresses,
            Func<IPAddress, CancellationToken, Task<bool>> accepts,
            Func<IPAddress, CancellationToken, Task<T>> open,
            Func<Exception, bool> isNetworkFailure,
            CancellationToken ct)
        {
            for (var i = 0; i < addresses.Count; i++)
            {
                var isLast = i == addresses.Count - 1;
                if (!isLast && !await accepts(addresses[i], ct))
                {
                    continue;
                }
                try
                {
                    return await open(addresses[i], ct);
                }
                catch (Exception ex) when (!isLast && isNetworkFailure(ex))
                {
                    // On to the next address.
                }
            }

            // Not reachable: IConnectionGuard never returns an empty list.
            throw new InvalidOperationException("No address to connect to.");
        }

        // The addresses come from IConnectionGuard, and every request opens its own client (DatabaseConnector), so a dead
        // first address would cost every request. SqlClient itself spends its whole connect timeout (15 s) on an address
        // that refuses, so each address but the last gets a quick TCP check first (OpenFirstAsync).
        internal static Task<SqlServerClient> OpenAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName, CancellationToken ct)
            => OpenFirstAsync(
                addresses,
                (address, token) => AcceptsTcpAsync(address, PortOf(settings), AddressCheckTimeout, token),
                async (address, token) =>
                {
                    var connection = new SqlConnection(ConnectionString(settings, address, databaseName));
                    try
                    {
                        await connection.OpenAsync(token);
                        return new SqlServerClient(connection);
                    }
                    catch (SqlException ex) when (SqlServerCertificateError.From(ex.InnerException, settings) is { } certificate)
                    {
                        // Not the next address (the exception is no SqlException, so it isn't a network failure), and never an
                        // unchecked connection instead.
                        await connection.DisposeAsync();
                        throw certificate;
                    }
                    catch
                    {
                        await connection.DisposeAsync();
                        throw;
                    }
                },
                ex => ex is SqlException sql && IsNetworkFailure(sql.InnerException),
                ct);

        // Closing a busy connection would wait as long as its work does, so that happens without the caller.
        public ValueTask DisposeAsync()
        {
            if (_lastWork is null || _lastWork.IsCompleted)
            {
                return _connection.DisposeAsync();
            }
            _ = DisposeLaterAsync(_lastWork);
            return ValueTask.CompletedTask;
        }

        private async Task DisposeLaterAsync(Task work)
        {
            try
            {
                await work;
            }
            catch (Exception)
            {
                // A stopped copy ends with an error, which its user has been told about.
            }
            await _connection.DisposeAsync();
        }
    }
}
