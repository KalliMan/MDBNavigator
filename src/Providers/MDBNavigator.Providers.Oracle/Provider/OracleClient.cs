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

        private OracleClient(ConnectionSettings settings, OracleConnections.Opened opened)
        {
            _connection = opened.Connection;
            _schema = opened.Schema;
            // The host the user typed and never the descriptor, which names addresses.
            DataSource = $"{settings.ServerName}:{(settings.Port > 0 ? settings.Port : OracleConnectDescriptor.DefaultPort)}";
            ProductName = OracleServerInfo.Parse(_connection.ServerVersion).ProductName;
            Schema = new OracleSchemaReader(_connection, _schema);
            Scripts = new OracleScriptGenerator();
            Queries = new OracleQueryRunner();
            Activity = new OracleActivityReader();
            TableData = new OracleTableEditor();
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
            var opened = await new OracleConnections(settings, addresses).OpenAsync(schema, pooled: true, ct);
            try
            {
                return new(settings, opened);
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

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }
}
