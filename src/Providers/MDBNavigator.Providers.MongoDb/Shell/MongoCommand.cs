using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // One command, read and checked as far as that goes without a server. What runs it (2.15c, 2.15d) picks its call by the type, and never
    // looks at the text again.
    // Every value is the driver's own. Every BsonDocument called Options has only names that MongoOptions knows for the method, each with a
    // value of the right kind; it is empty when none were given.
    internal abstract record MongoCommand
    {
        // Whether it changes anything in the server. Known without running it, for connections that may only read and for the demo's guests.
        internal abstract bool Writes { get; }

        // Why the app must not send it to FerretDB, for the user; null for a command that works there.
        internal virtual string? FerretDbRefusal => null;
    }

    internal abstract record MongoRead : MongoCommand
    {
        internal override bool Writes => false;
    }

    internal abstract record MongoWrite : MongoCommand
    {
        internal override bool Writes => true;
    }

    // ---- Reading: a collection's documents ----

    // find, and findOne, which is a find with Limit 1.
    internal sealed record MongoFind(string Collection, BsonDocument Filter) : MongoRead
    {
        internal BsonDocument? Projection { get; init; }
        internal BsonDocument? Sort { get; init; }
        // Null: no limit but the app's own. Never 0, which means the same to MongoDB.
        internal int? Limit { get; init; }
        internal int? Skip { get; init; }
        // The name of an index, or its keys.
        internal BsonValue? Hint { get; init; }
        internal BsonDocument? Collation { get; init; }
        // The user's wish; the app's own time limit is the most there is. Null for 0, which means "no limit" to MongoDB.
        internal int? MaxTimeMs { get; init; }
        // The plan instead of the documents: queryPlanner, executionStats or allPlansExecution. The last two run the query.
        internal string? Explain { get; init; }
    }

    // $out and $merge write their result into a collection.
    internal sealed record MongoAggregate(string Collection, IReadOnlyList<BsonDocument> Pipeline, BsonDocument Options) : MongoCommand
    {
        // As for find.
        internal string? Explain { get; init; }

        // An explained one too: what the server does with it then is its own affair.
        internal override bool Writes { get; } = Pipeline.Any(MongoReading.HasOutput);

        internal override string? FerretDbRefusal => !Writes ? null
            : Explain is not null ? "FerretDB would carry out a part of this: when it explains $out, it empties the collection or makes a new one. So the command wasn't sent."
            : Options.Contains("collation") ? "FerretDB would leave out the collation without a word, and write another result than you mean. So the command wasn't sent."
            : null;
    }

    // countDocuments, count with a filter, and count after a find, whose limit and skip count too.
    internal sealed record MongoCount(string Collection, BsonDocument Filter) : MongoRead
    {
        internal int? Limit { get; init; }
        internal int? Skip { get; init; }
        internal BsonValue? Hint { get; init; }
        internal BsonDocument? Collation { get; init; }
        internal int? MaxTimeMs { get; init; }
    }

    // estimatedDocumentCount, and count without a filter: from the server's own notes, without reading the documents.
    internal sealed record MongoEstimatedCount(string Collection) : MongoRead
    {
        internal int? MaxTimeMs { get; init; }
    }

    internal sealed record MongoDistinct(string Collection, string Field, BsonDocument Filter) : MongoRead;

    // ---- Reading: about the database ----

    internal sealed record MongoGetIndexes(string Collection) : MongoRead;

    internal sealed record MongoGetCollectionNames : MongoRead;

    internal sealed record MongoGetCollectionInfos : MongoRead;

    internal sealed record MongoDatabaseStats : MongoRead;

    // ---- Writing: documents ----

    internal sealed record MongoInsertOne(string Collection, BsonDocument Document) : MongoWrite;

    // At least one document. Ordered: the first one that fails ends it.
    internal sealed record MongoInsertMany(string Collection, IReadOnlyList<BsonDocument> Documents, bool Ordered) : MongoWrite;

    // updateOne, or updateMany (Many). Update: a document of update operators, or a pipeline (an array of documents).
    internal sealed record MongoUpdate(string Collection, bool Many, BsonDocument Filter, BsonValue Update, BsonDocument Options) : MongoWrite;

    internal sealed record MongoReplaceOne(string Collection, BsonDocument Filter, BsonDocument Replacement, BsonDocument Options) : MongoWrite;

    // deleteOne, or deleteMany (Many).
    internal sealed record MongoDelete(string Collection, bool Many, BsonDocument Filter) : MongoWrite;

    // These three answer with the document. Options "returnDocument" is "before" or "after"; the older ways to say it are turned into it.
    internal sealed record MongoFindOneAndUpdate(string Collection, BsonDocument Filter, BsonValue Update, BsonDocument Options) : MongoWrite;

    internal sealed record MongoFindOneAndReplace(string Collection, BsonDocument Filter, BsonDocument Replacement, BsonDocument Options) : MongoWrite;

    internal sealed record MongoFindOneAndDelete(string Collection, BsonDocument Filter, BsonDocument Options) : MongoWrite;

    // ---- Writing: collections, indexes and views ----

    internal sealed record MongoCreateIndex(string Collection, BsonDocument Keys, BsonDocument Options) : MongoWrite;

    // Index: its name, or its keys.
    internal sealed record MongoDropIndex(string Collection, BsonValue Index) : MongoWrite;

    internal sealed record MongoDropCollection(string Collection) : MongoWrite;

    internal sealed record MongoRenameCollection(string Collection, string NewName) : MongoWrite;

    internal sealed record MongoCreateCollection(string Name, BsonDocument Options) : MongoWrite
    {
        internal override string? FerretDbRefusal => !Options.Contains("collation") ? null
            : "FerretDB would leave out the collation without a word, and make a collection that compares texts by their bytes. So the command wasn't sent.";
    }

    internal sealed record MongoCreateView(string Name, string Source, IReadOnlyList<BsonDocument> Pipeline) : MongoWrite
    {
        internal override string? FerretDbRefusal
            => "FerretDB has no views. It would answer that all is well and make an ordinary, empty collection, so the command wasn't sent.";
    }
}
