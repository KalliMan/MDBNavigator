using MDBNavigator.Providers.Abstractions;
using System.Net;

namespace MDBNavigator.Providers.MongoDb
{
    // One request's hold on a shared MongoClient (MongoClusters), and the database it is about. One client for both MongoDB and
    // FerretDB: the few differences ask MongoServerInfo. Not called MongoClient: that is the driver's.
    internal sealed class MongoDatabaseClient : IDatabaseClient
    {
        // The database a request without one works in: mongosh's.
        private const string DefaultDatabase = "test";

        private readonly MongoClusters.Lease _lease;

        private MongoDatabaseClient(ConnectionSettings settings, MongoClusters.Lease lease, string? databaseName)
        {
            _lease = lease;
            DataSource = $"{settings.ServerName}:{settings.Port}";
            var database = string.IsNullOrEmpty(databaseName) ? DefaultDatabase : databaseName;
            Schema = new MongoSchemaReader(lease.Client, database, settings.DatabaseName);
            Queries = new MongoQueryRunner(lease.Client.GetDatabase(database), lease.Server, TimeProvider.System);
        }

        public string DataSource { get; }
        public ServerType ServerType => ServerType.MongoDB;
        public string ProductName => _lease.Server.ProductName;
        public ISchemaReader Schema { get; }
        public IScriptGenerator Scripts { get; } = new MongoScriptGenerator();
        public IQueryRunner Queries { get; }
        public IActivityReader Activity { get; } = new MongoActivityReader();
        public ITableEditor TableData { get; } = new MongoTableEditor();
        public ITableCopier TableCopy { get; } = new MongoTableCopier();
        public ITableImporter TableImport { get; } = new MongoTableImporter();
        public ITableTransferReader TransferReader { get; } = new MongoTransferReader();
        public ITableTransferWriter TransferWriter { get; } = new MongoTransferWriter();

        internal static async Task<MongoDatabaseClient> OpenAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName, CancellationToken ct)
            => new(settings, await MongoClusters.Lease.TakeAsync(settings, addresses, ct), databaseName);

        public ValueTask DisposeAsync()
        {
            _lease.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
