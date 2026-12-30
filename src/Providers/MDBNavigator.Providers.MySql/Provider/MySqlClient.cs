using MDBNavigator.Providers.Abstractions;
using MySqlConnector;
using System.Net;
using System.Security.Authentication;

namespace MDBNavigator.Providers.MySql
{
    // Owns the connection. The parts share it. One client for both MySQL and MariaDB: the few differences ask MySqlServerInfo.
    public sealed class MySqlClient : IDatabaseClient
    {
        // Sent to the server with every connection, so a DBA can tell this app's sessions from others.
        private const string ApplicationName = "MDBNavigator";

        // A server's sql_select_limit (global, or set by init_connect) would cut what the app reads itself: the lists of the tree,
        // a table's definition and the columns of its key, which Edit Data finds a row by. So a client's session has no limit, except
        // while the user's own SQL runs (MySqlQueryRunner).
        internal const string NoSelectLimitSql = "SET SESSION sql_select_limit = 18446744073709551615";

        internal const string SignInNeedsTls = "This account's sign-in method needs an encrypted connection, and the server doesn't offer one. "
            + "Switch TLS on on the database server.";
        internal const string SignInNotSupported = "This account's sign-in method isn't supported. "
            + "Use an account that signs in with caching_sha2_password or mysql_native_password.";

        private readonly MySqlConnection _connection;
        private readonly MySqlServerInfo _server;
        private readonly MySqlDataSource _dataSource;
        private readonly MySqlQueryRunner _runner;
        // See DisposeAfter.
        private Task? _lastWork;

        // Internal for the tests whose proxy has to read the statements, over a connection without TLS.
        // selectLimit: what the session's sql_select_limit was when the connection opened, for the runner to put back.
        internal MySqlClient(MySqlConnection connection, MySqlDataSource dataSource, ulong? selectLimit = null)
        {
            _connection = connection;
            _dataSource = dataSource;
            _server = MySqlServerInfo.Parse(connection.ServerVersion);
            Schema = new MySqlSchemaReader(connection, _server);
            Scripts = new MySqlScriptGenerator(connection, _server);
            _runner = new MySqlQueryRunner(connection, dataSource, _server, selectLimit);
            Queries = _runner;
            Activity = new MySqlActivityReader(connection, _server);
            TableData = new MySqlTableEditor(connection, _server);
            TableCopy = new MySqlTableCopier(this);
            TableImport = new MySqlTableImporter(this);
            TransferReader = new MySqlTransferReader(this);
            TransferWriter = new MySqlTransferWriter(this);
            TableSets = new MySqlTableSetWriter(this);
            Conversion = new MySqlObjectConverter(connection, _server);
        }

        // For MySqlTableCopier, which works with two clients, and for what fills a table (MySqlTableFill).
        internal MySqlConnection Connection => _connection;
        internal MySqlServerInfo Server => _server;
        // For a second connection with the same address, account and certificate check.
        internal MySqlDataSource Connections => _dataSource;
        internal bool IsBusy => _lastWork is { IsCompleted: false };

        // The connection is still busy with work that nobody waits for any more (a stopped table copy that hasn't ended yet).
        // It may end with an error, which its user has been told about.
        internal void DisposeAfter(Task work)
        {
            var done = work.ContinueWith(_ => { }, TaskScheduler.Default);
            _lastWork = _lastWork is null ? done : Task.WhenAll(_lastWork, done);
        }

        public string DataSource => _connection.DataSource;
        public ServerType ServerType => ServerType.MySQL;
        public string ProductName => _server.ProductName;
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

        // The addresses come from IConnectionGuard; settings.ServerName is never handed to the driver (see IDatabaseProvider).
        internal static string ConnectionString(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName)
        {
            var builder = new MySqlConnectionStringBuilder
            {
                // FailOver: in the given order, and on to the next only when the network connection itself failed, never after
                // the server answered.
                // The order is part of the pool's key (the connection string), so a host whose DNS answers rotate gets one pool per
                // order. That is harmless: a few more pooled connections, never a wrong one.
                Server = string.Join(',', addresses),
                LoadBalance = MySqlLoadBalance.FailOver,
                ConnectionProtocol = MySqlConnectionProtocol.Sockets,
                UserID = settings.UserName,
                Password = settings.Password,
                // Never VerifyCA or VerifyFull: with those the driver also accepts a bad certificate from a MariaDB server that
                // proves it knows the password's hash, and doesn't ask our own check (MySqlDataSources).
                SslMode = settings.EffectiveEncryption.Mode == EncryptionMode.Prefer ? MySqlSslMode.Preferred : MySqlSslMode.Required,
                // A server may answer a login with "go to this other server", which the guard never saw.
                ServerRedirectionMode = MySqlServerRedirectionMode.Disabled,
                // On, a hostile server could ask for any file this app can read.
                AllowLoadLocalInfile = false,
                // On, someone in between could get the password in plain text.
                AllowPublicKeyRetrieval = false,
                AllowUserVariables = true,
                AllowZeroDateTime = true,
                ConvertZeroDateTime = false,
                TreatTinyAsBoolean = false,
                GuidFormat = MySqlGuidFormat.None,
                UseAffectedRows = false,
                Pooling = true,
                ConnectionReset = true,
                ApplicationName = ApplicationName,
                // On Windows a false server can ask for a Windows sign-in, and the driver would start one with the account this app
                // runs as. A target name that can't exist (RFC 6761) normally makes Windows refuse before it answers the server.
                ServerSPN = "MySQL/none.invalid",
            };
            if (settings.Port > 0) builder.Port = (uint)settings.Port;
            // Without it no database is open, which MySQL allows.
            if (!string.IsNullOrEmpty(databaseName)) builder.Database = databaseName;
            return builder.ConnectionString;
        }

        internal static async Task<MySqlClient> OpenAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName, CancellationToken ct)
        {
            // The data source goes on to the runner: a run opens its own second connections from it (Stop, and the row limit's
            // look-up), so they get the same certificate check and the guard's checked addresses.
            var dataSource = MySqlDataSources
                .For(ConnectionString(settings, addresses, databaseName), settings.ServerName, settings.EffectiveEncryption.ChecksCertificate);
            var connection = dataSource.CreateConnection();
            try
            {
                await connection.OpenAsync(ct);
                return new MySqlClient(connection, dataSource, await LiftSelectLimitAsync(connection, ct));
            }
            catch (Exception ex)
            {
                await connection.DisposeAsync();
                if (SignInProblem(ex) is { } problem)
                {
                    // No inner exception: ConnectionOpener would append its text.
                    throw new NotSupportedException(problem);
                }
                throw;
            }
        }

        // Both statements in one round trip. LIMIT 1, because a limit of 0 gives no row. The value is read and put back as it is,
        // never as DEFAULT: init_connect may have set it, and DEFAULT is the global one.
        private static async Task<ulong> LiftSelectLimitAsync(MySqlConnection connection, CancellationToken ct)
        {
            await using var command = new MySqlCommand("SELECT @@SESSION.sql_select_limit LIMIT 1; " + NoSelectLimitSql, connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            var limit = reader.GetUInt64(0);
            // To the SET's answer, which is where its error would be.
            while (await reader.NextResultAsync(ct))
            {
            }
            return limit;
        }

        // The driver's own advice is about its settings, which the user can't change.
        internal static string? SignInProblem(Exception exception) => exception switch
        {
            MySqlException ex when NeedsTls(ex.ErrorCode, ex.Message) => SignInNeedsTls,
            // AuthenticationException: a Windows sign-in, which ServerSPN makes fail. The driver wraps its TLS errors.
            NotSupportedException or AuthenticationException => SignInNotSupported,
            _ => null
        };

        // The driver has no error number of its own for this (1042 is also "unreachable"), so the text decides; a text it changes
        // one day is shown as it is. Apart from SignInProblem, because a MySqlException can't be built outside the driver.
        internal static bool NeedsTls(MySqlErrorCode code, string message)
            => code == MySqlErrorCode.UnableToConnectToHost && message.StartsWith("Authentication method '", StringComparison.Ordinal);

        // A statement that the server didn't stop (MySqlQueryRunner.StillBusy) still runs on the connection. Closing it now would
        // put it into the pool while the server is working on it, and the next user of the pool would get it. So it is closed in the
        // background, when the server is done.
        public ValueTask DisposeAsync()
        {
            if ((_runner.StillBusy ?? (IsBusy ? _lastWork : null)) is not { } busy)
            {
                return _connection.DisposeAsync();
            }
            _ = DisposeWhenDoneAsync(busy);
            return ValueTask.CompletedTask;
        }

        private async Task DisposeWhenDoneAsync(Task busy)
        {
            try
            {
                await busy;
                await _connection.DisposeAsync();
            }
            catch (Exception)
            {
                // Nobody is waiting, and there is nothing left to do for a connection that is lost.
            }
        }
    }
}
