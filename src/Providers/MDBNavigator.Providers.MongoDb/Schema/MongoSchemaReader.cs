using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Schema;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MDBNavigator.Providers.MongoDb
{
    // What the tree shows. Collections are what ISchemaReader calls tables. MongoDB has no schemas: DatabaseSchema is the database's name,
    // as MySQL's provider has it, and the UI hides it.
    internal sealed class MongoSchemaReader : ISchemaReader
    {
        // How many documents a collection's fields are read from.
        internal const int SampleSize = 100;

        // Only names and types come, so a hundred documents with a thousand fields each have about 4 MB. Of larger ones fewer are read, and
        // the tree says of how many.
        internal const int MaxSampleBytes = 8 * 1024 * 1024;

        internal const string TooManyFields = "The first document of this collection has more fields than this app can read.";

        // For each command, on the server: a click in the tree must not keep it busy.
        private const int MaxTimeMs = 10_000;

        internal const string ViewDefinitions = "system.views";

        // MongoDB's own databases, listed last.
        private static readonly string[] OwnDatabases = ["admin", "config", "local"];

        private readonly IMongoClient _client;
        private readonly IMongoDatabase _database;
        private readonly string _name;
        private readonly string? _connectionDatabase;
        private readonly bool _isFerretDb;
        private readonly MongoSampling _sampling;
        private readonly TimeProvider _clock;

        // connectionDatabase: the Database field of the connection, for a user who may not list the databases.
        public MongoSchemaReader(IMongoClient client, string databaseName, string? connectionDatabase, bool isFerretDb, MongoSampling sampling, TimeProvider clock)
        {
            _client = client;
            _database = client.GetDatabase(databaseName);
            _name = databaseName;
            _connectionDatabase = string.IsNullOrWhiteSpace(connectionDatabase) ? null : connectionDatabase;
            _isFerretDb = isFerretDb;
            _sampling = sampling;
            _clock = clock;
        }

        public Task<IEnumerable<DbDatabase>> GetDatabases(CancellationToken ct = default) => RequestAsync(DatabasesAsync, ct);

        public Task<IEnumerable<DbTable>> GetTables(CancellationToken ct = default) => RequestAsync(TablesAsync, ct);

        public Task<IEnumerable<DbView>> GetViews(CancellationToken ct = default) => RequestAsync(ViewsAsync, ct);

        public Task<TableDefinition> GetTableDefinition(string schema, string table, CancellationToken ct = default)
            => RequestAsync(limited => DefinitionAsync(table, limited), ct);

        // What the scripts are made from: a collection or a view as the server describes it. Options: how it was made; null when the user may
        // not see that. Indexes: null when the user may not list them, and for a view, which has none.
        internal sealed record Description(bool IsView, BsonDocument? Options, List<BsonDocument>? Indexes);

        internal Task<Description> DescribeAsync(string name, CancellationToken ct) => RequestAsync(async limited =>
        {
            BsonDocument? options = null;
            var filter = new BsonDocument("name", name);
            List<BsonDocument> found;
            try
            {
                found = await FirstToLastAsync(new BsonDocument { { "listCollections", 1 }, { "filter", filter } }, limited);
                options = found.FirstOrDefault()?.GetValue("options", new BsonDocument()).AsBsonDocument;
            }
            catch (MongoDatabaseException ex) when (ex.Code == MongoErrors.Unauthorized)
            {
                found = await ListAsync(limited, filter);
            }
            var isView = FoundOne(found, name).GetValue("type", "") == "view";
            return new Description(isView, options, isView ? null : await ListIndexesAsync(name, limited));
        }, ct);

        // For the insert script. Of a collection only: nothing can be inserted into a view.
        internal Task<List<MongoFields.Field>> SampledFieldsAsync(string collection, CancellationToken ct) => RequestAsync(async limited =>
        {
            var found = FoundOne(await ListAsync(limited, new BsonDocument("name", collection)), collection);
            return found.GetValue("type", "") == "view" ? throw NotFound(collection) : MongoFields.Read(await _sampling.RunAsync(() => SampleAsync(collection, limited), limited));
        }, ct);

        // Every request of the tree: with one time limit for all its commands, and its errors in this provider's words.
        private Task<T> RequestAsync<T>(Func<CancellationToken, Task<T>> request, CancellationToken ct)
            => MongoPatience.WithinAsync(MongoPatience.Answer, _clock, limited => MongoErrors.Run(() => request(limited)), ct);

        private async Task<IEnumerable<DbDatabase>> DatabasesAsync(CancellationToken ct)
        {
            List<string> names;
            try
            {
                // MongoDB answers a user without the right to list them all with those the user has rights in. "authorizedDatabases", which
                // asks for that, isn't sent: FerretDB refuses it.
                var command = new BsonDocument { { "listDatabases", 1 }, { "nameOnly", true } };
                using var answer = await MongoErrors.Run(() => MongoCommands.RunRawAsync(_client.GetDatabase(MongoClusters.DefaultSignInDatabase), null, command, ct));
                names = MongoCursor.ReadAll(answer, "databases").Select(NameOf).ToList();
            }
            catch (MongoDatabaseException ex) when (ex.Code == MongoErrors.Unauthorized && _connectionDatabase is not null)
            {
                names = [];
            }
            if (names.Count == 0 && _connectionDatabase is not null)
            {
                names.Add(_connectionDatabase);
            }
            return names
                .OrderBy(name => OwnDatabases.Contains(name))
                .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(name => new DbDatabase { InternalId = name, Name = name })
                .ToList();
        }

        private async Task<IEnumerable<DbTable>> TablesAsync(CancellationToken ct)
            => (await ListAsync(ct))
                .Where(collection => collection.GetValue("type", "collection") != "view")
                .Select(NameOf)
                // Where MongoDB keeps its views, and the tree shows those under Views. Dropping or renaming it from its menu would take
                // all of them away.
                .Where(name => name != ViewDefinitions)
                .Order(ByName)
                .Select(name => new DbTable { DatabaseSchema = _name, Name = name })
                .ToList();

        private async Task<IEnumerable<DbView>> ViewsAsync(CancellationToken ct)
        {
            var filter = new BsonDocument("type", "view");
            List<BsonDocument> views;
            try
            {
                views = await FirstToLastAsync(new BsonDocument { { "listCollections", 1 }, { "filter", filter } }, ct);
            }
            // Whoever may not list the collections still gets the names of those they may read, without how a view is made.
            catch (MongoDatabaseException ex) when (ex.Code == MongoErrors.Unauthorized)
            {
                views = (await ListAsync(ct)).Where(collection => collection.GetValue("type", "") == "view").ToList();
            }
            return views.OrderBy(NameOf, ByName).Select(view =>
            {
                var options = view.GetValue("options", new BsonDocument()).AsBsonDocument;
                return new DbView
                {
                    DatabaseSchema = _name,
                    Name = NameOf(view),
                    ViewOn = options.TryGetValue("viewOn", out var source) ? MongoText.Shorten(source.AsString) : null,
                    Pipeline = options.TryGetValue("pipeline", out var pipeline) ? MongoText.Stages(pipeline.AsBsonArray) : null
                };
            }).ToList();
        }

        // Indexes is null when the user may not list them, although they may read the collection.
        private async Task<TableDefinition> DefinitionAsync(string table, CancellationToken ct)
        {
            FoundOne(await ListAsync(ct, new BsonDocument("name", table)), table);
            var sample = await SampleAsync(table, ct);
            return new TableDefinition
            {
                Columns = MongoFields.From(sample),
                SampleSize = sample.Count,
                Indexes = await ListIndexesAsync(table, ct) is { } indexes ? MongoText.Indexes(indexes) : null
            };
        }

        // A collection that isn't there looks like an empty one to find.
        private static BsonDocument FoundOne(List<BsonDocument> found, string name) => found.Count > 0 ? found[0] : throw NotFound(name);

        internal static DatabaseObjectNotFoundException NotFound(string name) => new($"The collection {name} doesn't exist, or you may not read it.");

        public Task<IEnumerable<DbProcedure>> GetStoredProcedures(CancellationToken ct = default) => Task.FromResult<IEnumerable<DbProcedure>>([]);

        public Task<IEnumerable<DbProcedure>> GetFunctions(CancellationToken ct = default) => Task.FromResult<IEnumerable<DbProcedure>>([]);

        // Documents have no foreign keys, so this never becomes available.
        public Task<DatabaseDiagram> GetDiagram(CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MongoDB, DatabaseFeature.Diagram);

        public Task<CompletionSchema> GetCompletionSchema(CancellationToken ct = default)
            => RequestAsync(async limited => await new MongoCompletion(_database, _isFerretDb, _sampling, _clock).ReadAsync(await ListAsync(limited), limited), ct);

        // For the AI's explanation of a query plan, and there are no plans here (AskAssistantHandler refuses before it asks).
        public Task<IReadOnlyList<IndexKey>> GetIndexKeys(IReadOnlyList<string> tables, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<IndexKey>>([]);

        // Names and types only, of the collections the user may read: that needs no right to list them.
        private Task<List<BsonDocument>> ListAsync(CancellationToken ct, BsonDocument? filter = null)
            => FirstToLastAsync(ListCommand(filter), ct);

        internal static BsonDocument ListCommand(BsonDocument? filter = null)
            => new() { { "listCollections", 1 }, { "nameOnly", true }, { "authorizedCollections", true }, { "filter", filter, filter is not null } };

        // The newest documents: from the end in the order they are stored. MongoDB reads only those of a collection; a time series it has to
        // sort, so when that takes too long the first documents are taken. FerretDB is asked for the first ones at once, as for autocomplete
        // (MongoCompletion): for the newest it reads the whole collection, seconds of work for each click of each guest of the demo.
        private async Task<List<BsonDocument>> SampleAsync(string collection, CancellationToken ct)
        {
            var isNewest = !_isFerretDb;
            var find = new BsonDocument
            {
                { "find", collection }, { "sort", new BsonDocument("$natural", -1), isNewest }, { "limit", SampleSize }, { "projection", MongoFields.Projection }, { "maxTimeMS", MaxTimeMs }
            };
            try
            {
                return await ReadAsync();
            }
            catch (MongoDatabaseException ex) when (ex.Code == MongoErrors.MaxTimeMSExpired && isNewest)
            {
                find.Remove("sort");
                return await ReadAsync();
            }

            async Task<List<BsonDocument>> ReadAsync()
            {
                var (documents, isWhole) = await MongoCursor.ReadFirstAsync(_database, find, SampleSize, MaxSampleBytes, _isFerretDb, ct);
                // None would look like an empty collection.
                return isWhole || documents.Count > 0 ? documents : throw new MongoDatabaseException(TooManyFields);
            }
        }

        // Null when the user may not list them.
        private async Task<List<BsonDocument>?> ListIndexesAsync(string collection, CancellationToken ct)
        {
            try
            {
                return await FirstToLastAsync(new BsonDocument("listIndexes", collection), ct);
            }
            catch (MongoDatabaseException ex) when (ex.Code == MongoErrors.Unauthorized)
            {
                return null;
            }
        }

        // "system." collections last. Also for getCollectionNames.
        internal static readonly Comparer<string> ByName = Comparer<string>.Create((a, b) =>
        {
            var own = IsOwn(a).CompareTo(IsOwn(b));
            var name = own != 0 ? own : StringComparer.OrdinalIgnoreCase.Compare(a, b);
            // Two names that differ only in case are two collections.
            return name != 0 ? name : string.CompareOrdinal(a, b);
        });

        internal static bool IsOwn(string name) => name.StartsWith("system.", StringComparison.Ordinal);

        // Of a collection, a view or a database. Those of a real server have at most 255 bytes.
        internal static string NameOf(BsonDocument entry) => MongoText.Shorten(entry["name"].AsString);

        private Task<List<BsonDocument>> FirstToLastAsync(BsonDocument command, CancellationToken ct)
            => MongoCursor.ReadAllAsync(_database, command.Add("maxTimeMS", MaxTimeMs), _isFerretDb, ct);
    }
}
