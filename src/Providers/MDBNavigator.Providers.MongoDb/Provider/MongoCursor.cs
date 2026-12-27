using MongoDB.Bson;
using MongoDB.Bson.IO;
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
        // The most that is read of a list which the app needs as a whole: collections, views, indexes. As many bytes as one full batch of
        // MongoDB's, which is a hundred thousand names. No real database comes near; a server that never ends its list must not fill the memory.
        internal const int MaxListed = 100_000;
        internal const int MaxListBytes = 16 * 1024 * 1024;

        // The most answers in a row that bring nothing and promise more. Real servers send hardly any.
        internal const int MaxEmptyAnswers = 1000;

        internal static readonly string TooLong = FormattableString.Invariant($"The server's list is too long for this app, which reads at most {MaxListed:N0} entries or {MaxListBytes / 1024 / 1024} MB.");
        internal const string NothingComes = "The server goes on answering without a document and without an end, so the app stopped asking.";

        private const int EmptyListBytes = 5;

        // Closing is a courtesy: a server closes a forgotten cursor by itself after ten minutes.
        private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(3);

        private readonly IMongoDatabase _database;
        private readonly IClientSessionHandle _session;
        private RawBsonDocument? _answer;
        private long _id;
        private int _emptyAnswers;
        private string _collection = "";
        // The call in flight, or the last one.
        private Task _call = Task.CompletedTask;

        private MongoCursor(IMongoDatabase database, IClientSessionHandle session)
        {
            _database = database;
            _session = session;
        }

        // The documents of the last call, read while they are asked for. Each only until the next one, and none after the next call.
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

        private Task CallAsync(BsonDocument command, string batch, CancellationToken ct) => _call = CallCoreAsync(command, batch, ct);

        private async Task CallCoreAsync(BsonDocument command, string batch, CancellationToken ct)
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
                var list = ((RawBsonArray)cursor[batch]).Slice;
                _emptyAnswers = list.Length > EmptyListBytes ? 0 : _emptyAnswers + 1;
                return HasMore && _emptyAnswers > MaxEmptyAnswers ? throw new MongoDatabaseException(NothingComes) : DocumentsOf(list);
            });
        }

        // Not RawBsonArray's own way through its documents: that one keeps every document it ever made until the end, and an answer has room
        // for six million empty ones.
        internal static IEnumerable<RawBsonDocument> DocumentsOf(IByteBuffer list)
        {
            using var reader = new BsonBinaryReader(new ByteBufferStream(list, ownsBuffer: false));
            // In its bytes a list is a document with the names 0, 1, 2.
            reader.ReadStartDocument();
            while (reader.ReadBsonType() is var type && type != BsonType.EndOfDocument)
            {
                reader.SkipName();
                if (type != BsonType.Document)
                {
                    throw new FormatException("Not a document.");
                }
                using var document = new RawBsonDocument(reader.ReadRawBsonDocument());
                yield return document;
            }
        }

        // Also after Stop, when the server doesn't know yet that nobody wants the rest.
        public async ValueTask DisposeAsync()
        {
            // A call that nobody waits for any more (FerretDB, MongoLeftBehind) still uses the session, and writes the answer when it comes. So
            // the cursor is closed after it, in the background. Whoever left the call behind has its error.
            if (!_call.IsCompleted)
            {
                _ = _call.ContinueWith(_ => DisposeAsync().AsTask(), TaskScheduler.Default).Unwrap();
                return;
            }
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

        // All documents of a command that has few of them, such as a list of collections. Too many are an error: a part of a list would
        // look like the whole.
        internal static async Task<List<BsonDocument>> ReadAllAsync(IMongoDatabase database, BsonDocument command, bool isFerretDb, CancellationToken ct)
            => await ReadFirstAsync(database, command, MaxListed, MaxListBytes, isFerretDb, ct) is { IsWhole: true, Documents: var documents } ? documents : throw new MongoDatabaseException(TooLong);

        // As many documents as there is room for, for a caller who says how many there were.
        // isFerretDb: each further call gets the command's own maxTimeMS again. FerretDB works on when nobody waits any more, and forgets
        // the limit of the first call. What all calls together may take, the caller limits.
        internal static async Task<(List<BsonDocument> Documents, bool IsWhole)> ReadFirstAsync(IMongoDatabase database, BsonDocument command, int maxDocuments, long maxBytes,
            bool isFerretDb, CancellationToken ct)
        {
            int? maxTimeMs = isFerretDb && command.TryGetValue("maxTimeMS", out var limit) ? limit.ToInt32() : null;
            await using var cursor = await OpenAsync(database, command, ct);
            var documents = new List<BsonDocument>();
            while (true)
            {
                maxBytes -= AddTo(documents, cursor.Batch, maxDocuments, maxBytes, out var isWhole);
                if (!isWhole || !cursor.HasMore)
                {
                    return (documents, isWhole);
                }
                await cursor.FetchAsync(null, maxTimeMs, ct);
            }
        }

        // The list of an answer that has no cursor.
        internal static List<BsonDocument> ReadAll(RawBsonDocument answer, string list)
        {
            var documents = new List<BsonDocument>();
            AddTo(documents, DocumentsOf(((RawBsonArray)answer[list]).Slice), MaxListed, MaxListBytes, out var isWhole);
            return isWhole ? documents : throw new MongoDatabaseException(TooLong);
        }

        // Returns the bytes of those it added. Looks at a document's size before it makes objects of it.
        private static long AddTo(List<BsonDocument> documents, IEnumerable<RawBsonDocument> batch, int maxDocuments, long maxBytes, out bool isWhole)
        {
            long bytes = 0;
            foreach (var document in batch)
            {
                if (documents.Count == maxDocuments || bytes + document.Slice.Length > maxBytes)
                {
                    isWhole = false;
                    return bytes;
                }
                bytes += document.Slice.Length;
                documents.Add(document.Materialize(MongoColumns.Lenient));
            }
            isWhole = true;
            return bytes;
        }
    }
}
