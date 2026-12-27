using MDBNavigator.Providers.Abstractions.Schema;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MDBNavigator.Providers.MongoDb
{
    // The names for autocomplete and the assistant: every collection, and the fields from a sample of each. A server keeps no list of the
    // fields, so this is one command for each collection, and every limit here is for a database with many, or a server that means harm.
    internal sealed class MongoCompletion
    {
        // The first ones by name have their fields in the list.
        internal const int MaxSampled = 200;
        internal const int MaxCollections = 10_000;

        // What a real server allows for a name with its database's.
        private const int MaxNameLength = 255;

        // All names and types together, as characters.
        internal const int MaxText = 2_000_000;

        // A hundred documents with fifty fields each have about 200 KB. Of larger ones fewer are read.
        private const int MaxSampleBytes = 2 * 1024 * 1024;
        private const int MaxAllBytes = 16 * 1024 * 1024;

        // On the server, for each collection. A view can take any time.
        private const int MaxTimeMs = 1000;

        // For all of them together. Someone waits in front of an editor, or for the assistant.
        internal static readonly TimeSpan SampleTime = TimeSpan.FromSeconds(5);

        private const int AtTheSameTime = 4;

        private readonly IMongoDatabase _database;
        private readonly string _name;
        private readonly bool _isFerretDb;
        private readonly MongoSampling _sampling;
        private readonly TimeProvider _clock;

        internal MongoCompletion(IMongoDatabase database, bool isFerretDb, MongoSampling sampling, TimeProvider clock)
        {
            _database = database;
            _name = database.DatabaseNamespace.DatabaseName;
            _isFerretDb = isFerretDb;
            _sampling = sampling;
            _clock = clock;
        }

        // listed: the answer of listCollections.
        internal async Task<CompletionSchema> ReadAsync(IReadOnlyList<BsonDocument> listed, CancellationToken ct)
        {
            // The server's own ("system.views", the buckets of a time series) are left out, as other databases' catalogs are.
            var found = listed.Select(entry => (Name: entry["name"].AsString, Type: entry.GetValue("type", "collection")))
                .Where(entry => entry.Name.Length is > 0 and <= MaxNameLength && MongoCommandReader.IsCollectionName(entry.Name) && MongoFieldPaths.IsShowable(entry.Name)
                    && !MongoSchemaReader.IsOwn(entry.Name))
                .OrderBy(entry => entry.Name, MongoSchemaReader.ByName)
                .ToList();
            var (samples, areAll, isForNow) = await SampleAsync([.. found.Take(MaxSampled)], ct);
            var isCut = !areAll || found.Count > MaxSampled;

            var room = MaxText;
            var relations = new List<CompletionRelation>();
            for (var i = 0; i < found.Count; i++)
            {
                var (name, type) = found[i];
                var written = MongoNames.Collection(name);
                room -= name.Length + written.Length;
                if (i == MaxCollections || room < 0)
                {
                    isCut = true;
                    break;
                }
                List<MongoFieldPaths.Field>? fields = null;
                if (i < samples.Length && samples[i] is { } sample)
                {
                    fields = sample.Fields;
                    isCut |= sample.IsCut;
                    var length = fields.Sum(field => field.Path.Length + field.Type.Length);
                    if (length > room)
                    {
                        (fields, isCut) = (null, true);
                    }
                    else
                    {
                        room -= length;
                    }
                }
                relations.Add(new CompletionRelation
                {
                    Schema = _name,
                    Name = name,
                    Written = written,
                    Kind = type == "view" ? "view" : "table",
                    ColumnsUnknown = fields is null,
                    Columns = fields is null ? [] : fields.ConvertAll(ColumnOf)
                });
            }
            return new CompletionSchema
            {
                SearchPath = [_name],
                Schemas = [_name],
                Relations = relations,
                // MongoDB's operators are in the UI (mongoWords.ts), which knows them without a server.
                Functions = [],
                Truncated = isCut,
                ColumnsMissingForNow = isForNow
            };
        }

        private static CompletionColumn ColumnOf(MongoFieldPaths.Field field)
            => new() { Name = field.Path, DataType = field.Type, NotForAssistant = !MongoFieldPaths.IsName(field.Path) };

        private sealed record Sample(List<MongoFieldPaths.Field> Fields, bool IsCut);

        // Null for a collection whose fields aren't known: the user may not read it, its view fails, or the time was over.
        // AreAll: each was asked. A slow server, or one with much to say, is asked for fewer.
        // IsForNow: the time was over while others had all the places (MongoSampling). The editor then asks again soon, not after minutes.
        private async Task<(Sample?[] Samples, bool AreAll, bool IsForNow)> SampleAsync(IReadOnlyList<(string Name, BsonValue Type)> collections, CancellationToken ct)
        {
            var samples = new Sample?[collections.Count];
            long left = MaxAllBytes;
            var (asked, sent) = (0, 0);
            using var timer = new CancellationTokenSource(SampleTime, _clock);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
            try
            {
                await Parallel.ForEachAsync(Enumerable.Range(0, collections.Count), new ParallelOptions { MaxDegreeOfParallelism = AtTheSameTime, CancellationToken = stop.Token }, async (i, limited) =>
                {
                    if (Interlocked.Read(ref left) <= 0)
                    {
                        return;
                    }
                    Interlocked.Increment(ref asked);
                    try
                    {
                        // One that gets no place before the time is over isn't asked: its collection is there without fields.
                        samples[i] = await _sampling.RunAsync(() => MongoErrors.Run(async () =>
                        {
                            Interlocked.Increment(ref sent);
                            var (documents, isWhole) = await MongoCursor.ReadFirstAsync(_database, CommandFor(collections[i]), MongoSchemaReader.SampleSize, MaxSampleBytes, _isFerretDb, limited);
                            Interlocked.Add(ref left, -documents.Sum(document => (long)document.ToBson().Length));
                            // None that fits the limit isn't an empty collection.
                            return isWhole || documents.Count > 0 ? new Sample(MongoFieldPaths.Read(documents, out var isCut), isCut) : null;
                        }), limited);
                    }
                    // Without a connection there is nothing to go on with, and names without fields would stay in the editor for minutes.
                    catch (MongoDatabaseException ex) when (stop.IsCancellationRequested || ex.Message is not (MongoErrors.ConnectionLost or MongoErrors.TooBusy))
                    {
                    }
                });
            }
            catch (OperationCanceledException) when (timer.IsCancellationRequested && !ct.IsCancellationRequested)
            {
            }
            return (samples, asked == collections.Count && !timer.IsCancellationRequested, sent < asked);
        }

        // The newest documents of a collection, as in the tree. FerretDB would read the whole collection for that and sort it, and it has to be
        // quick here, so there it is the first ones. A view gives what it gives.
        private BsonDocument CommandFor((string Name, BsonValue Type) collection)
        {
            var isNewest = !_isFerretDb && collection.Type == "collection";
            return new BsonDocument
            {
                { "find", collection.Name }, { "sort", new BsonDocument("$natural", -1), isNewest }, { "limit", MongoSchemaReader.SampleSize }, { "projection", MongoFieldPaths.Projection },
                { "maxTimeMS", MaxTimeMs }
            };
        }
    }
}
