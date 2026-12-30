using MDBNavigator.Providers.Abstractions;
using MongoDB.Driver;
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

        private MongoDatabaseClient(ConnectionSettings settings, MongoClusters.Lease lease, string database)
        {
            _lease = lease;
            DataSource = $"{settings.ServerName}:{settings.Port}";
            var schema = new MongoSchemaReader(lease.Client, database, settings.DatabaseName, lease.Server.IsFerretDb, lease.Sampling, TimeProvider.System);
            Schema = schema;
            var scripts = new MongoScriptGenerator(database, schema, lease.Server.IsFerretDb);
            Scripts = scripts;
            Conversion = new MongoObjectConverter(scripts, schema, lease.Server.IsFerretDb, settings.IsReadOnly);
            var own = lease.Client.GetDatabase(database);
            IsReadOnly = settings.IsReadOnly;
            Language = new MongoCommandLanguage(settings.IsReadOnly, lease.Server.IsFerretDb);
            Queries = new MongoQueryRunner(own, MongoWriter.For(settings, own), lease.Server, TimeProvider.System);
        }

        public string DataSource { get; }
        public ServerType ServerType => ServerType.MongoDB;
        public string ProductName => _lease.Server.ProductName;
        public bool IsReadOnly { get; }
        public ICommandLanguage Language { get; }
        public ISchemaReader Schema { get; }
        public IScriptGenerator Scripts { get; }
        public IQueryRunner Queries { get; }
        public IActivityReader Activity { get; } = new MongoActivityReader();
        public ITableEditor TableData { get; } = new MongoTableEditor();
        public ITableCopier TableCopy { get; } = new MongoTableCopier();
        public ITableImporter TableImport { get; } = new MongoTableImporter();
        public ITableTransferReader TransferReader { get; } = new MongoTransferReader();
        public ITableTransferWriter TransferWriter { get; } = new MongoTransferWriter();
        public ITableSetWriter TableSets { get; } = new MongoTableSetWriter();
        public IObjectConverter Conversion { get; }

        internal static async Task<MongoDatabaseClient> OpenAsync(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses, string? databaseName, CancellationToken ct)
        {
            var database = string.IsNullOrWhiteSpace(databaseName) ? DefaultDatabase : databaseName;
            // Before anything is sent. The driver refuses such a name too, in words of its own and only when a client is there already. The
            // connection's own database is also where the user is looked up.
            if ((Refusal(settings.DatabaseName) ?? Refusal(database)) is { } refusal)
            {
                throw refusal;
            }
            return Create(settings, await MongoClusters.Lease.TakeAsync(settings, addresses, ct), database);
        }

        // The lease is this function's from here on: a client that can't be made gives it back. Otherwise the shared MongoClient would never
        // be free again, and would ask its server every 30 seconds for as long as the app runs.
        internal static MongoDatabaseClient Create(ConnectionSettings settings, MongoClusters.Lease lease, string database)
        {
            try
            {
                return new(settings, lease, database);
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        // Only what no server can have. What else a name may not have differs between servers, and they say so themselves.
        private static MongoDatabaseException? Refusal(string? name)
            => string.IsNullOrWhiteSpace(name) || DatabaseNamespace.IsValid(name) ? null : new(InvalidName(name));

        internal static string InvalidName(string name) => $"There can't be a MongoDB database named \"{name}\": such a name has no dot and no null character.";

        public ValueTask DisposeAsync()
        {
            // A read that FerretDB still works on (MongoLeftBehind) needs the shared client until its answer has come. Giving the lease back at
            // once would let the idle sweep end the client under it, and the run's user would get the place back too early.
            var work = Queries.ServerWork;
            if (work.IsCompleted)
            {
                _lease.Dispose();
            }
            else
            {
                _ = work.ContinueWith(_ => _lease.Dispose(), TaskScheduler.Default);
            }
            return ValueTask.CompletedTask;
        }
    }
}
