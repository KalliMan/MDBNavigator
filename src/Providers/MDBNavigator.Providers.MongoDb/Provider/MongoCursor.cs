using MongoDB.Bson;
using MongoDB.Driver;

namespace MDBNavigator.Providers.MongoDb
{
    // A command that answers with documents in batches, and the calls that fetch the next ones. Not the driver's own cursor: that one
    // builds every document up as objects, throws for bytes that aren't UTF-8, and doesn't pass a time limit on, which FerretDB needs.
    // All its calls are in one session of the server's. Another session may not fetch from a cursor, and without one here the driver would
    // take any free one for each call.
    // The driver's exceptions come through as MongoErrors makes them.
    internal sealed class MongoCursor : IAsyncDisposable
    {
        // Closing is a courtesy: a server closes a forgotten cursor by itself after ten minutes.
        private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(3);

        private readonly IMongoDatabase _database;
        private readonly IClientSessionHandle _session;
        private RawBsonDocument? _answer;
        private long _id;
        private string _collection = "";

        private MongoCursor(IMongoDatabase database, IClientSessionHandle session)
        {
            _database = database;
            _session = session;
        }

        // The documents of the last call. Only until the next one: their bytes are given back then.
        internal IEnumerable<RawBsonDocument> Batch { get; private set; } = [];

        // False: the batch is the last one.
        internal bool HasMore => _id != 0;

        internal static async Task<MongoCursor> OpenAsync(IMongoDatabase database, BsonDocument command, CancellationToken ct)
        {
            var session = await MongoErrors.Run(() => database.Client.StartSessionAsync(new ClientSessionOptions { CausalConsistency = false }, ct));
            var cursor = new MongoCursor(database, session);
            try
            {
                await cursor.CallAsync(command, "firstBatch", ct);
                return cursor;
            }
            catch
            {
                await cursor.DisposeAsync();
                throw;
            }
        }

        // batchSize: null leaves it to the server. maxTimeMs: only for FerretDB; MongoDB refuses it here and counts on from the first call.
        internal Task FetchAsync(int? batchSize, int? maxTimeMs, CancellationToken ct)
        {
            var command = new BsonDocument { { "getMore", _id }, { "collection", _collection } };
            command.Add("batchSize", batchSize ?? 0, batchSize is not null);
            command.Add("maxTimeMS", maxTimeMs ?? 0, maxTimeMs is not null);
            return CallAsync(command, "nextBatch", ct);
        }

        private async Task CallAsync(BsonDocument command, string batch, CancellationToken ct)
        {
            Batch = [];
            _answer?.Dispose();
            _answer = null;
            Batch = await MongoErrors.Run(async () =>
            {
                _answer = await MongoCommands.RunRawAsync(_database, _session, command, ct);
                var cursor = _answer["cursor"].AsBsonDocument;
                // "smoke.films", "smoke.$cmd.listCollections": the part behind the database is what the next calls ask for.
                _collection = cursor["ns"].AsString[(_database.DatabaseNamespace.DatabaseName.Length + 1)..];
                _id = cursor["id"].ToInt64();
                return cursor[batch].AsBsonArray.Cast<RawBsonDocument>();
            });
        }

        // Also after Stop, when the server doesn't know yet that nobody wants the rest.
        public async ValueTask DisposeAsync()
        {
            Batch = [];
            _answer?.Dispose();
            _answer = null;
            if (_id != 0)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(CloseTimeout);
                    var command = new BsonDocument { { "killCursors", _collection }, { "cursors", new BsonArray { _id } } };
                    (await MongoCommands.RunRawAsync(_database, _session, command, timeout.Token)).Dispose();
                }
                catch (Exception ex) when (ex is OperationCanceledException || MongoErrors.From(ex) is not null)
                {
                    // The result is complete, or its own error is on the way to the user.
                }
                _id = 0;
            }
            _session.Dispose();
        }

        // All documents of a command that has few of them, such as a list of collections.
        internal static async Task<List<BsonDocument>> ReadAllAsync(IMongoDatabase database, BsonDocument command, CancellationToken ct)
        {
            await using var cursor = await OpenAsync(database, command, ct);
            var documents = new List<BsonDocument>();
            while (true)
            {
                documents.AddRange(cursor.Batch.Select(document => document.Materialize(MongoColumns.Lenient)));
                if (!cursor.HasMore)
                {
                    return documents;
                }
                await cursor.FetchAsync(null, null, ct);
            }
        }
    }
}
