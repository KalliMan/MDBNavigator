using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // What a reading command sends to the server, and what comes back.
    // Command: without maxTimeMS, which MongoTimeLimit decides. MaxTimeMs: the user's own.
    // UsesCollation: FerretDB drops it without a word, and the user has to know.
    internal sealed record MongoReadCommand(BsonDocument Command, MongoReadCommand.Kind Answer, int? MaxTimeMs = null, bool UsesCollation = false)
    {
        internal enum Kind
        {
            // Documents in batches (MongoCursor).
            Documents,
            // The names of the collections, sorted as in the tree.
            CollectionNames,
            // One document, with the number of documents in "n"; or none, which is 0.
            CountedDocuments,
            // The answer itself, with the number in "n".
            Count,
            // The answer itself, with a list in "values". The column has the name of the field.
            Values,
            // The answer itself is the document.
            Whole
        }

        // The collection it reads, where the server says nothing about one that isn't there.
        internal string? Collection { get; init; }

        // The column of Values.
        internal string? Field { get; init; }

        internal bool IsCount => Answer is Kind.Count or Kind.CountedDocuments;

        internal const string CountColumn = "count";
        internal const string NameColumn = "name";

        // batchSize, maxRows: what the app reads at once, and at most (null: everything). One document more than maxRows is asked for, which
        // tells a result that is over from one that is cut.
        internal static MongoReadCommand From(MongoCommand command, int batchSize, int? maxRows)
        {
            var first = maxRows is { } most && most < batchSize ? most + 1 : batchSize;
            var read = command switch
            {
                MongoFind { Explain: { } verbosity } find => Explained(Find(find), verbosity, find.MaxTimeMs, find.Collation is not null),
                MongoFind find => new(Batched(Find(find), find.Limit, maxRows, first), Kind.Documents, find.MaxTimeMs, find.Collation is not null),
                MongoAggregate { Explain: { } verbosity } aggregate => Explained(Aggregate(aggregate, []), verbosity, MaxTimeOf(aggregate), aggregate.Options.Contains("collation")),
                MongoAggregate aggregate => new(Aggregate(aggregate, new BsonDocument("batchSize", first)), Kind.Documents, MaxTimeOf(aggregate), aggregate.Options.Contains("collation")),
                MongoCount count => new(Count(count), Kind.CountedDocuments, count.MaxTimeMs, count.Collation is not null),
                MongoEstimatedCount count => new(new BsonDocument("count", count.Collection), Kind.Count, count.MaxTimeMs),
                MongoDistinct distinct => new(new BsonDocument { { "distinct", distinct.Collection }, { "key", distinct.Field }, { "query", distinct.Filter } }, Kind.Values) { Field = distinct.Field },
                MongoGetIndexes indexes => new(new BsonDocument("listIndexes", indexes.Collection), Kind.Documents),
                // As the tree asks: a user who may not list the collections gets the names of those they may read.
                MongoGetCollectionNames => new(new BsonDocument { { "listCollections", 1 }, { "nameOnly", true }, { "authorizedCollections", true } }, Kind.CollectionNames),
                MongoGetCollectionInfos => new(new BsonDocument("listCollections", 1), Kind.Documents),
                MongoDatabaseStats => new(new BsonDocument("dbStats", 1), Kind.Whole),
                _ => throw new ArgumentOutOfRangeException(nameof(command))
            };
            return read with
            {
                Collection = command switch
                {
                    MongoFind { Explain: null } find => find.Collection,
                    MongoAggregate { Explain: null } aggregate => aggregate.Collection,
                    MongoCount count => count.Collection,
                    MongoEstimatedCount count => count.Collection,
                    MongoDistinct distinct => distinct.Collection,
                    _ => null
                }
            };
        }

        private static BsonDocument Find(MongoFind find)
        {
            var command = new BsonDocument { { "find", find.Collection }, { "filter", find.Filter } };
            Add(command, "projection", find.Projection);
            Add(command, "sort", find.Sort);
            Add(command, "skip", find.Skip);
            Add(command, "limit", find.Limit);
            Add(command, "hint", find.Hint);
            Add(command, "collation", find.Collation);
            return command;
        }

        // The limit lets the server do no more than is shown: with it, a sort of a million documents keeps only the first ones.
        private static BsonDocument Batched(BsonDocument command, int? limit, int? maxRows, int first)
        {
            if (maxRows is { } most && most < int.MaxValue && (limit is null || limit > most))
            {
                command["limit"] = most + 1;
            }
            command["batchSize"] = first;
            return command;
        }

        internal static BsonDocument Aggregate(MongoAggregate aggregate, BsonDocument cursor)
        {
            var command = new BsonDocument { { "aggregate", aggregate.Collection }, { "pipeline", new BsonArray(aggregate.Pipeline) }, { "cursor", cursor } };
            command.AddRange(aggregate.Options.Where(option => option.Name != "maxTimeMS"));
            return command;
        }

        internal static int? MaxTimeOf(MongoAggregate aggregate) => aggregate.Options.TryGetValue("maxTimeMS", out var time) ? time.AsInt32 : null;

        // As mongosh's countDocuments. The "count" command would answer from its notes after a crash, and wrongly in a sharded cluster.
        private static BsonDocument Count(MongoCount count)
        {
            var pipeline = new BsonArray { new BsonDocument("$match", count.Filter) };
            if (count.Skip is { } skip)
            {
                pipeline.Add(new BsonDocument("$skip", skip));
            }
            if (count.Limit is { } limit)
            {
                pipeline.Add(new BsonDocument("$limit", limit));
            }
            pipeline.Add(new BsonDocument("$group", new BsonDocument { { "_id", 1 }, { "n", new BsonDocument("$sum", 1) } }));
            var command = new BsonDocument { { "aggregate", count.Collection }, { "pipeline", pipeline }, { "cursor", new BsonDocument() } };
            Add(command, "hint", count.Hint);
            Add(command, "collation", count.Collation);
            return command;
        }

        // The user's own command, without the app's limit: a plan with one more limit in it would puzzle its reader.
        private static MongoReadCommand Explained(BsonDocument command, string verbosity, int? maxTimeMs, bool usesCollation)
            => new(new BsonDocument { { "explain", command }, { "verbosity", verbosity } }, Kind.Whole, maxTimeMs, usesCollation);

        private static void Add(BsonDocument command, string name, BsonValue? value)
        {
            if (value is not null)
            {
                command.Add(name, value);
            }
        }

        private static void Add(BsonDocument command, string name, int? value)
        {
            if (value is { } number)
            {
                command.Add(name, number);
            }
        }
    }
}
