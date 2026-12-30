using MDBNavigator.Providers.Abstractions;
using Npgsql;
using System.Net;
using System.Net.Sockets;

namespace MDBNavigator.Providers.PostgreSQL
{
    // Owns the connection. The parts share it.
    public sealed class PostgresClient : IDatabaseClient
    {
        // Sent to the server with every connection, so a DBA (and this app's own activity view) can tell its sessions from others.
        private const string ApplicationName = "MDBNavigator";

        private readonly NpgsqlConnection _connection;

        // Work that goes on although its caller has its answer: a stopped copy whose server doesn't answer.
        private Task? _lastWork;

        private PostgresClient(NpgsqlConnection connection)
        {
            _connection = connection;
            Schema = new PostgresSchemaReader(connection);
            Scripts = new PostgresScriptGenerator(connection);
            Queries = new PostgresQueryRunner(connection);
            Activity = new PostgresActivityReader(connection);
            TableData = new PostgresTableEditor(connection);
            TableCopy = new PostgresTableCopier(connection);
            TableImport = new PostgresTableImporter(connection);
            TransferReader = new PostgresTransferReader(connection);
            TransferWriter = new PostgresTransferWriter(this, connection);
            TableSets = new PostgresTableSetWriter(connection);
            Conversion = new PostgresObjectConverter(connection);
        }

        public string DataSource => _connection.DataSource;
        public ServerType ServerType => ServerType.PostgreSQL;
        public string ProductName => "PostgreSQL";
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

        // For the table copier of another client, which reads from this connection.
        internal NpgsqlConnection Connection => _connection;

        // The addresses come from IConnectionGuard; settings.ServerName is never handed to Npgsql (see IDatabaseProvider).
        internal static async Task<PostgresClient> OpenAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName, CancellationToken ct)
        {
            var builder = new NpgsqlConnectionStringBuilder
            {
                Username = settings.UserName,
                Password = settings.Password,
                // Npgsql hides the server's error DETAIL by default (it may contain row values). In a database
                // tool the user is the database user, and the detail is what explains the error
                // (e.g. which objects block a DROP), so it is shown.
                IncludeErrorDetail = true,
                ApplicationName = ApplicationName,
            };

            // Require, not VerifyFull, also when checking: PostgresDataSources does the check (Npgsql's own would throw when its
            // callback is replaced). Prefer encrypts when the server offers it; both accept any certificate unless checked.
            var encryption = settings.EffectiveEncryption;
            builder.SslMode = encryption.Mode == EncryptionMode.Prefer ? SslMode.Prefer : SslMode.Require;

            if (settings.Port > 0) builder.Port = settings.Port;
            if (!string.IsNullOrEmpty(databaseName)) builder.Database = databaseName;

            // Npgsql tries each address of a host name until one accepts the connection ("localhost" is often ::1
            // and 127.0.0.1, and the server may listen on only one). Given the addresses instead, this does the same:
            // the next address is tried only when the network connection itself failed, never after the server
            // answered (a wrong password isn't retried) and not after a timeout (which would double the wait).
            for (var i = 0; i < addresses.Count; i++)
            {
                builder.Host = addresses[i].ToString();
                var connection = PostgresDataSources.For(builder.ConnectionString, settings.ServerName, encryption.ChecksCertificate).CreateConnection();
                try
                {
                    await connection.OpenAsync(ct);
                    return new PostgresClient(connection);
                }
                catch (NpgsqlException ex) when (ex.InnerException is ServerCertificateException certificate)
                {
                    // Not another address: the same server answers there, and a refused certificate is never given up for an
                    // unchecked connection.
                    await connection.DisposeAsync();
                    throw certificate;
                }
                catch (NpgsqlException ex) when (i < addresses.Count - 1 && ex.InnerException is SocketException)
                {
                    await connection.DisposeAsync();
                }
                catch
                {
                    await connection.DisposeAsync();
                    throw;
                }
            }

            // Not reachable: IConnectionGuard never returns an empty list.
            throw new InvalidOperationException("No address to connect to.");
        }

        // The connection stays open until this work ends. Its error is seen here.
        internal void DisposeAfter(Task work) => _lastWork = work;

        // Npgsql refuses to close a connection that is in the middle of a COPY, so that happens later, without the caller.
        public ValueTask DisposeAsync()
        {
            if (_lastWork is null)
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
