using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using System.Globalization;

namespace MDBNavigator.Providers.MongoDb
{
    // What a writing command sends to the server, and how its answer becomes one row (MongoWriteAnswer).
    // Name: the method as the user wrote it, for messages. Target: the collection, view or index's collection it is about.
    // Command: without maxTimeMS, which MongoTimeLimit decides.
    internal sealed record MongoWriteCommand(string Name, string Target, BsonDocument Command, Func<RawBsonDocument, MongoWriteAnswer> Read)
    {
        // The user's own maxTimeMS.
        internal int? MaxTimeMs { get; init; }

        // MongoDB takes it only in the database "admin".
        internal bool InAdmin { get; init; }

        // Changes one document after the other, and MongoDB keeps those it has done when something ends it. FerretDB takes them all back:
        // each command is one transaction of PostgreSQL's there.
        internal bool InParts { get; init; }

        // Only explained, which changes nothing in MongoDB. FerretDB does make or empty the collection of $out: the app refuses it there
        // (MongoAggregate.FerretDbRefusal).
        internal bool IsPlan { get; init; }

        // For createIndex: what helps when several documents have the same value.
        internal string? DuplicatesHint { get; init; }

        // What the tree has to look at again, also when the command fails.
        internal IReadOnlyList<ChangedObject> Changes { get; init; } = [];

        private const string NoCollection = "There is no collection with this name, so nothing was dropped.";
        private const string IndexIsThere = "There is an index with these keys and this name already, so nothing was made.";

        // database: the one the command runs in.
        internal static MongoWriteCommand From(MongoCommand command, string database) => command switch
        {
            MongoInsertOne insert => InsertOne(insert),
            MongoInsertMany insert => InsertMany(insert),
            MongoUpdate update => Update(update.Many ? "updateMany" : "updateOne", update.Collection, update.Filter, update.Update, update.Many, update.Options),
            MongoReplaceOne replace => Update("replaceOne", replace.Collection, replace.Filter, replace.Replacement, many: false, replace.Options),
            MongoDelete delete => Delete(delete),
            MongoFindOneAndUpdate find => FindOneAnd("findOneAndUpdate", find.Collection, find.Filter, find.Update, find.Options),
            MongoFindOneAndReplace find => FindOneAnd("findOneAndReplace", find.Collection, find.Filter, find.Replacement, find.Options),
            MongoFindOneAndDelete find => FindOneAnd("findOneAndDelete", find.Collection, find.Filter, null, find.Options),
            MongoCreateIndex index => CreateIndex(index),
            MongoDropIndex index => new("dropIndex", index.Collection, new BsonDocument { { "dropIndexes", index.Collection }, { "index", index.Index } },
                _ => new(Row(new("index", index.Index.IsString ? index.Index : NameOf(index.Index.AsBsonDocument)), new("dropped", true)))) { Changes = [new(index.Collection, ObjectChange.Definition)] },
            // Without the name of what was dropped in the answer there was nothing to drop. Both servers call that a success.
            MongoDropCollection drop => new("drop", drop.Collection, new BsonDocument("drop", drop.Collection), answer => answer.Contains("ns")
                ? new(Row(new("collection", drop.Collection), new("dropped", true)))
                : new(Row(new("collection", drop.Collection), new("dropped", false))) { Notice = NoCollection }) { Changes = [new(drop.Collection, ObjectChange.List)] },
            MongoRenameCollection rename => new("renameCollection", rename.Collection,
                new BsonDocument { { "renameCollection", $"{database}.{rename.Collection}" }, { "to", $"{database}.{rename.NewName}" } },
                _ => new(Row(new("collection", rename.NewName), new("renamed", true))))
                { InAdmin = true, Changes = [new(rename.Collection, ObjectChange.List), new(rename.NewName, ObjectChange.List)] },
            MongoCreateCollection create => new("createCollection", create.Name, new BsonDocument("create", create.Name).AddRange(create.Options),
                _ => new(Row(new("collection", create.Name), new("created", true)))) { Changes = [new(create.Name, ObjectChange.List)] },
            MongoCreateView view => new("createView", view.Name, new BsonDocument { { "create", view.Name }, { "viewOn", view.Source }, { "pipeline", new BsonArray(view.Pipeline) } },
                _ => new(Row(new("view", view.Name), new("created", true)))) { Changes = [new(view.Name, ObjectChange.List)] },
            // An explained one too. It answers with the plan.
            MongoAggregate { Writes: true } aggregate => Aggregate(aggregate, database),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };

        private static MongoWriteCommand InsertOne(MongoInsertOne insert)
        {
            var document = WithId(insert.Document);
            return new("insertOne", insert.Collection, new BsonDocument { { "insert", insert.Collection }, { "documents", new BsonArray { document } } },
                answer => MongoWriteAnswer.OfInsert(answer, 1, isOrdered: true, _ => Row(new BsonElement("insertedId", document["_id"])))) { Changes = [new(insert.Collection, ObjectChange.Contents)] };
        }

        private static MongoWriteCommand InsertMany(MongoInsertMany insert)
        {
            var documents = new BsonArray(insert.Documents.Select(WithId));
            // Its answer is a row only when every document was inserted.
            return new("insertMany", insert.Collection, new BsonDocument { { "insert", insert.Collection }, { "documents", documents }, { "ordered", insert.Ordered } },
                answer => MongoWriteAnswer.OfInsert(answer, documents.Count, insert.Ordered,
                    count => Row(new("insertedCount", count), new("insertedIds", new BsonArray(documents.Select(document => document["_id"])))))) { InParts = true, Changes = [new(insert.Collection, ObjectChange.Contents)] };
        }

        // The server would make the _id too, and not tell which. First, as the server keeps it.
        private static BsonDocument WithId(BsonDocument document)
            => document.Contains("_id") ? document : new BsonDocument("_id", ObjectId.GenerateNewId()).AddRange(document);

        private static MongoWriteCommand Update(string name, string collection, BsonDocument filter, BsonValue update, bool many, BsonDocument options)
        {
            var one = new BsonDocument { { "q", filter }, { "u", update }, { "multi", many } };
            one.AddRange(options);
            return new(name, collection, new BsonDocument { { "update", collection }, { "updates", new BsonArray { one } } }, MongoWriteAnswer.OfUpdate)
                { InParts = many, Changes = MayAppear(collection, options) };
        }

        private static MongoWriteCommand Delete(MongoDelete delete)
        {
            var one = new BsonDocument { { "q", delete.Filter }, { "limit", delete.Many ? 0 : 1 } };
            return new(delete.Many ? "deleteMany" : "deleteOne", delete.Collection, new BsonDocument { { "delete", delete.Collection }, { "deletes", new BsonArray { one } } }, MongoWriteAnswer.OfDelete)
                { InParts = delete.Many };
        }

        // change: null removes the document.
        private static MongoWriteCommand FindOneAnd(string name, string collection, BsonDocument filter, BsonValue? change, BsonDocument options)
        {
            var command = new BsonDocument { { "findAndModify", collection }, { "query", filter } };
            command.Add(change is null ? new BsonElement("remove", true) : new BsonElement("update", change));
            foreach (var option in options)
            {
                switch (option.Name)
                {
                    case "maxTimeMS":
                        break;
                    case "projection":
                        command.Add("fields", option.Value);
                        break;
                    case "returnDocument":
                        command.Add("new", option.Value == "after");
                        break;
                    default:
                        command.Add(option);
                        break;
                }
            }
            return new(name, collection, command, MongoWriteAnswer.OfFindAndModify) { MaxTimeMs = MaxTimeOf(options), Changes = MayAppear(collection, options) };
        }

        private static MongoWriteCommand CreateIndex(MongoCreateIndex index)
        {
            var name = index.Options.GetValue("name", NameOf(index.Keys)).AsString;
            var one = new BsonDocument { { "key", index.Keys }, { "name", name } };
            one.AddRange(index.Options.Where(option => option.Name != "name"));
            return new("createIndex", index.Collection, new BsonDocument { { "createIndexes", index.Collection }, { "indexes", new BsonArray { one } } }, answer =>
            {
                var isNew = answer.GetValue("numIndexesBefore", 0) != answer.GetValue("numIndexesAfter", 1);
                return new(Row(new("index", name), new("created", isNew)), -1) { Notice = isNew ? null : IndexIsThere };
            }) { Changes = [new(index.Collection, ObjectChange.Definition)], DuplicatesHint = MongoDuplicates.Hint(index) };
        }

        // The name that mongosh and every driver give an index: year_-1_title_1. The keys can be a server's too, and there anything can stand
        // for the 1: an old index can have true or an empty document.
        internal static string NameOf(BsonDocument keys)
            => string.Join('_', keys.Select(key => $"{key.Name}_{(key.Value.IsString ? key.Value.AsString
                : key.Value.IsNumeric ? Convert.ToString(key.Value.ToDouble(), CultureInfo.InvariantCulture) : MongoText.JsonOf(key.Value))}"));

        private static MongoWriteCommand Aggregate(MongoAggregate aggregate, string database)
        {
            var name = aggregate.Pipeline.LastOrDefault()?.Names.LastOrDefault() == "$out" ? "aggregate with $out" : "aggregate with $merge";
            var command = MongoReadCommand.Aggregate(aggregate, []);
            if (aggregate.Explain is { } verbosity)
            {
                return new(name, aggregate.Collection, new BsonDocument { { "explain", command }, { "verbosity", verbosity } }, MongoWriteAnswer.OfExplain)
                    { IsPlan = true, MaxTimeMs = MongoReadCommand.MaxTimeOf(aggregate) };
            }
            var (targetDatabase, target) = OutputOf(aggregate.Pipeline, database);
            // $out makes a new collection and puts it in the place of the old one at the end; $merge writes as an update does.
            return new(name, target ?? aggregate.Collection, command,
                _ => new(Row(new BsonElement("writtenTo", targetDatabase == database ? target ?? "" : $"{targetDatabase}.{target}"))))
                {
                    MaxTimeMs = MongoReadCommand.MaxTimeOf(aggregate),
                    InParts = name.EndsWith("$merge", StringComparison.Ordinal),
                    Changes = target is not null && targetDatabase == database ? [new(target, ObjectChange.Contents)] : []
                };
        }

        // 'copy', { db, coll }, and for $merge the same in "into". A null collection: the server says what is wrong with it.
        private static (string Database, string? Collection) OutputOf(IReadOnlyList<BsonDocument> pipeline, string database)
        {
            var stage = pipeline.LastOrDefault() ?? [];
            var target = stage.TryGetValue("$out", out var output) ? output : stage.GetValue("$merge", BsonNull.Value) is BsonDocument merge && merge.Contains("into") ? merge["into"] : stage.GetValue("$merge", BsonNull.Value);
            return target switch
            {
                BsonString name => (database, name.Value),
                BsonDocument both => (both.GetValue("db", BsonNull.Value) is BsonString { Value: var other } ? other : database, both.GetValue("coll", BsonNull.Value) is BsonString { Value: var name } ? name : null),
                _ => (database, null)
            };
        }

        // An update makes a collection only when it may insert.
        private static IReadOnlyList<ChangedObject> MayAppear(string collection, BsonDocument options)
            => options.GetValue("upsert", false).AsBoolean ? [new(collection, ObjectChange.Contents)] : [];

        private static int? MaxTimeOf(BsonDocument options) => options.TryGetValue("maxTimeMS", out var time) ? time.AsInt32 : null;

        private static RawBsonDocument Row(params BsonElement[] elements) => MongoWriteAnswer.Raw(new BsonDocument(elements.AsEnumerable()));
    }
}
