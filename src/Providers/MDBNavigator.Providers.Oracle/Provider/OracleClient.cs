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
        private readonly List<Task> _leftBehind = [];

        private OracleClient(ConnectionSettings settings, OracleConnections connections, OracleConnections.Opened opened)
        {
            _connection = opened.Connection;
            _schema = opened.Schema;
            Connections = connections;
            Session = opened.Session;
            // The host the user typed and never the descriptor, which names addresses.
            DataSource = $"{settings.ServerName}:{(settings.Port > 0 ? settings.Port : OracleConnectDescriptor.DefaultPort)}";
            Server = OracleServerInfo.Parse(_connection.ServerVersion);
            ProductName = Server.ProductName;
            VersionNotes = Server.VersionNotes;
            Schema = new OracleSchemaReader(_connection, _schema);
            var scripts = new OracleScriptGenerator(_connection, _schema);
            Scripts = scripts;
            Queries = _runner = new OracleQueryRunner(_connection, connections, opened.Session);
            Activity = new OracleActivityReader(_connection, _schema, opened.Session);
            TableData = _editor = new OracleTableEditor(_connection, connections, opened.Session, _schema);
            TableCopy = new OracleTableCopier(this);
            TableImport = new OracleTableImporter(this);
            TransferReader = new OracleTransferReader(this);
            TransferWriter = new OracleTransferWriter(this);
            TableSets = new OracleTableSetWriter(this);
            Conversion = new OracleObjectConverter(this, scripts);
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

        // For the parts that need more than one of these, and for a copy, which also reads from another client.
        internal OracleConnection Connection => _connection;
        internal OracleConnections Connections { get; }
        internal OracleSession Session { get; }
        internal OracleServerInfo Server { get; }
        internal string OpenSchema => _schema;

        // For work on the connection that outlives its request: the connection is closed only after it.
        internal void DisposeAfter(Task work) => _leftBehind.Add(work);

        internal void CheckSchema(string schema)
        {
            if (schema != _schema)
            {
                throw new InvalidScriptException("For Oracle the schema is the database: the two must be the same.");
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
            var busy = _leftBehind.Concat(new[] { _runner.StillBusy, _editor.StillBusy }.OfType<Task>()).ToList();
            if (busy.Count == 0)
            {
                return _connection.DisposeAsync();
            }
            _ = CloseLaterAsync(Task.WhenAll(busy));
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
