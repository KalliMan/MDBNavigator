using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using System.Net;

namespace MDBNavigator.Providers.Oracle
{
    // Owns the connection. The parts share it.
    public sealed class OracleClient : IDatabaseClient
    {
        private readonly OracleConnection _connection;
        // The schema that is open: what the app calls the database (spec, decision 7).
        private readonly string _schema;
        private readonly OracleQueryRunner _runner;
        private readonly OracleTableEditor _editor;

        private OracleClient(ConnectionSettings settings, OracleConnections connections, OracleConnections.Opened opened)
        {
            _connection = opened.Connection;
            _schema = opened.Schema;
            // The host the user typed and never the descriptor, which names addresses.
            DataSource = $"{settings.ServerName}:{(settings.Port > 0 ? settings.Port : OracleConnectDescriptor.DefaultPort)}";
            var server = OracleServerInfo.Parse(_connection.ServerVersion);
            ProductName = server.ProductName;
            VersionNotes = server.VersionNotes;
            Schema = new OracleSchemaReader(_connection, _schema);
            Scripts = new OracleScriptGenerator(_connection, _schema);
            Queries = _runner = new OracleQueryRunner(_connection, connections, opened.Session);
            Activity = new OracleActivityReader(_connection, _schema, opened.Session);
            TableData = _editor = new OracleTableEditor(_connection, connections, opened.Session, _schema);
            TableCopy = new OracleTableCopier();
            TableImport = new OracleTableImporter();
            TransferReader = new OracleTransferReader();
            TransferWriter = new OracleTransferWriter();
            TableSets = new OracleTableSetWriter();
            Conversion = new OracleObjectConverter();
        }

        // schema: null for the user's own. The addresses come from IConnectionGuard (see IDatabaseProvider).
        internal static async Task<OracleClient> OpenAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? schema, CancellationToken ct)
        {
            var connections = new OracleConnections(settings, addresses);
            var opened = await connections.OpenAsync(schema, pooled: true, ct);
            try
            {
                return new(settings, connections, opened);
            }
            catch
            {
                await opened.Connection.DisposeAsync();
                throw;
            }
        }

        public string DataSource { get; }
        public ServerType ServerType => ServerType.Oracle;
        public string ProductName { get; }
        public string? VersionNotes { get; }
        public string? OpenDatabaseName => _schema;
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

        // A statement that the server didn't stop still runs on the connection, and closing it would wait for the server (tried). So it is
        // closed in the background, when the server is done.
        public ValueTask DisposeAsync()
        {
            if ((_runner.StillBusy ?? _editor.StillBusy) is not { } busy)
            {
                return _connection.DisposeAsync();
            }
            _ = CloseLaterAsync(busy);
            return ValueTask.CompletedTask;
        }

        private async Task CloseLaterAsync(Task busy)
        {
            try
            {
                await busy;
                await _connection.DisposeAsync();
            }
            catch (Exception)
            {
                // Nobody waits for it, and it may be lost already.
            }
        }
    }
}
