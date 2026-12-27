using MongoDB.Bson;
using static MDBNavigator.Providers.MongoDb.Tests.MongoScriptTesting;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // Every method and what may follow it: what a statement becomes.
    public class MongoCommandTests
    {
        private static BsonDocument Doc(string json) => BsonDocument.Parse(json);

        private static BsonDocument[] Docs(params string[] json) => [.. json.Select(Doc)];

        [Fact]
        public void Find()
        {
            Assert.Equal(new MongoFind("films", []), Command("db.films.find()"));
            Assert.Equal(new MongoFind("films", []), Command("db.films.find({})"));
            Assert.Equal(new MongoFind("films", Doc("{ year: 2006 }")) { Projection = Doc("{ title: 1, _id: 0 }") },
                Command("db.films.find({ year: 2006 }, { title: 1, _id: 0 })"));
        }

        [Fact]
        public void What_follows_a_find()
        {
            Assert.Equal(
                new MongoFind("films", Doc("{ year: 2006 }"))
                {
                    Projection = Doc("{ title: 1 }"), Sort = Doc("{ year: -1, title: 1 }"), Limit = 10, Skip = 20, Hint = "year_1",
                    Collation = Doc("{ locale: 'en' }"), MaxTimeMs = 500, Explain = "executionStats"
                },
                Command("""
                    db.films
                      .find({ year: 2006 })            // a comment
                      .projection({ title: 1 })
                      .sort({ year: -1, title: 1 })
                      .limit(10).skip(20)
                      .hint("year_1")
                      .collation({ locale: "en" })
                      .maxTimeMS(500)
                      .pretty()
                      .explain("executionStats")
                    """));
            Assert.Equal(Doc("{ year: 1 }"), Command<MongoFind>("db.films.find().hint({ year: 1 })").Hint);
            Assert.Equal("queryPlanner", Command<MongoFind>("db.films.find().explain()").Explain);
            Assert.Equal(new MongoFind("films", []), Command("db.films.find().toArray()"));
        }

        // As in mongosh.
        [Fact]
        public void The_last_of_two_counts_and_0_is_no_limit()
        {
            Assert.Equal(3, Command<MongoFind>("db.films.find().limit(1).limit(3)").Limit);
            Assert.Equal(Doc("{ b: 1 }"), Command<MongoFind>("db.films.find({}, { a: 1 }).projection({ b: 1 })").Projection);
            Assert.Equal(new MongoFind("films", []), Command("db.films.find().limit(0).skip(0).maxTimeMS(0)"));
        }

        [Fact]
        public void FindOne_is_a_find_with_a_limit()
            => Assert.Equal(new MongoFind("films", Doc("{ a: 1 }")) { Projection = Doc("{ b: 1 }"), Limit = 1 }, Command("db.films.findOne({ a: 1 }, { b: 1 })"));

        [Fact]
        public void Counting()
        {
            Assert.Equal(new MongoCount("films", []), Command("db.films.countDocuments()"));
            Assert.Equal(new MongoCount("films", Doc("{ a: 1 }")), Command("db.films.countDocuments({ a: 1 })"));
            Assert.Equal(new MongoEstimatedCount("films"), Command("db.films.estimatedDocumentCount()"));
            Assert.Equal(new MongoEstimatedCount("films"), Command("db.films.count()"));
            Assert.Equal(new MongoCount("films", Doc("{ a: 1 }")), Command("db.films.count({ a: 1 })"));
            Assert.Equal(new MongoEstimatedCount("films") { MaxTimeMs = 5 }, Command("db.films.find().sort({ a: 1 }).maxTimeMS(5).count()"));
            Assert.Equal(new MongoCount("films", []) { Limit = 2, Skip = 1 }, Command("db.films.find().limit(2).skip(1).count()"));
            Assert.Equal(new MongoCount("films", Doc("{ a: 1 }")) { Hint = "a_1", Collation = Doc("{ locale: 'en' }") },
                Command("db.films.find({ a: 1 }).hint('a_1').collation({ locale: 'en' }).count()"));
        }

        [Fact]
        public void Aggregate()
        {
            var aggregate = Command<MongoAggregate>("db.films.aggregate([{ $match: { a: 1 } }, { $limit: 5 }], { allowDiskUse: true, maxTimeMS: 100.0, let: { x: 1 } })");
            Assert.Equal("films", aggregate.Collection);
            Assert.Equal(Docs("{ $match: { a: 1 } }", "{ $limit: 5 }"), aggregate.Pipeline);
            Assert.Equal(Doc("{ allowDiskUse: true, maxTimeMS: 100, let: { x: 1 } }"), aggregate.Options);
            Assert.Null(aggregate.Explain);

            // The stages as arguments of their own.
            Assert.Equal(Docs("{ $match: { a: 1 } }", "{ $limit: 5 }", "{ $skip: 1 }"),
                Command<MongoAggregate>("db.films.aggregate({ $match: { a: 1 } }, { $limit: 5 }, { $skip: 1 })").Pipeline);
            Assert.Empty(Command<MongoAggregate>("db.films.aggregate()").Pipeline);
            Assert.Empty(Command<MongoAggregate>("db.films.aggregate([])").Pipeline);
            Assert.Equal("allPlansExecution", Command<MongoAggregate>("db.films.aggregate([]).pretty().explain('allPlansExecution')").Explain);
            Assert.Null(Command<MongoAggregate>("db.films.aggregate([]).toArray()").Explain);
        }

        [Fact]
        public void Distinct_and_indexes()
        {
            Assert.Equal(new MongoDistinct("films", "actors.name", []), Command("db.films.distinct('actors.name')"));
            Assert.Equal(new MongoDistinct("films", "a", Doc("{ b: 1 }")), Command("db.films.distinct('a', { b: 1 })"));
            Assert.Equal(new MongoGetIndexes("films"), Command("db.films.getIndexes()"));
        }

        [Fact]
        public void About_the_database()
        {
            Assert.Equal(new MongoGetCollectionNames(), Command("db.getCollectionNames()"));
            Assert.Equal(new MongoGetCollectionInfos(), Command("db.getCollectionInfos()"));
            Assert.Equal(new MongoDatabaseStats(), Command("db.stats()"));
        }

        [Fact]
        public void Inserting()
        {
            Assert.Equal(new MongoInsertOne("films", Doc("{ a: 1 }")), Command("db.films.insertOne({ a: 1 })"));
            Assert.Equal(new MongoInsertOne("films", []), Command("db.films.insertOne({})"));
            var many = Command<MongoInsertMany>("db.films.insertMany([{ a: 1 }, {}])");
            Assert.Equal(Docs("{ a: 1 }", "{}"), many.Documents);
            Assert.True(many.Ordered);
            Assert.False(Command<MongoInsertMany>("db.films.insertMany([{ a: 1 }], { ordered: false })").Ordered);
        }

        [Fact]
        public void Updating()
        {
            Assert.Equal(new MongoUpdate("films", false, Doc("{ a: 1 }"), Doc("{ $set: { b: 2 }, $unset: { c: '' } }"), []),
                Command("db.films.updateOne({ a: 1 }, { $set: { b: 2 }, $unset: { c: '' } })"));
            Assert.Equal(new MongoUpdate("films", true, [], Doc("{ $inc: { b: 2 } }"), Doc("{ upsert: true, arrayFilters: [{ 'x.a': 1 }], collation: { locale: 'en' }, hint: 'a_1' }")),
                Command("db.films.updateMany({}, { $inc: { b: 2 } }, { upsert: true, arrayFilters: [{ 'x.a': 1 }], collation: { locale: 'en' }, hint: 'a_1' })"));
            // A pipeline.
            Assert.Equal(new BsonArray(Docs("{ $set: { b: '$a' } }")), Command<MongoUpdate>("db.films.updateOne({}, [{ $set: { b: '$a' } }])").Update);
            // One that makes a document of the filter, when there is none.
            Assert.Equal(new MongoUpdate("films", false, Doc("{ a: 1 }"), Doc("{ $set: {} }"), Doc("{ upsert: true }")), Command("db.films.updateOne({ a: 1 }, { $set: {} }, { upsert: true })"));
            // Only one of the operators is empty.
            Assert.Equal(Doc("{ $set: { b: 2 }, $unset: {} }"), Command<MongoUpdate>("db.films.updateOne({}, { $set: { b: 2 }, $unset: {} })").Update);
            Assert.Equal(new MongoReplaceOne("films", Doc("{ a: 1 }"), Doc("{ b: 2 }"), Doc("{ upsert: true }")), Command("db.films.replaceOne({ a: 1 }, { b: 2 }, { upsert: true })"));
            Assert.Equal(new MongoReplaceOne("films", [], [], []), Command("db.films.replaceOne({}, {})"));
        }

        [Fact]
        public void Deleting()
        {
            Assert.Equal(new MongoDelete("films", false, Doc("{ a: 1 }")), Command("db.films.deleteOne({ a: 1 })"));
            Assert.Equal(new MongoDelete("films", true, []), Command("db.films.deleteMany({})"));
        }

        [Fact]
        public void Finding_one_to_change_it()
        {
            Assert.Equal(new MongoFindOneAndUpdate("films", Doc("{ a: 1 }"), Doc("{ $set: { b: 2 } }"), Doc("{ sort: { a: 1 }, projection: { b: 1 }, returnDocument: 'after', arrayFilters: [] }")),
                Command("db.films.findOneAndUpdate({ a: 1 }, { $set: { b: 2 } }, { sort: { a: 1 }, projection: { b: 1 }, returnDocument: 'after', arrayFilters: [] })"));
            Assert.Equal(new MongoFindOneAndReplace("films", Doc("{ a: 1 }"), Doc("{ b: 2 }"), Doc("{ upsert: true }")),
                Command("db.films.findOneAndReplace({ a: 1 }, { b: 2 }, { upsert: true })"));
            Assert.Equal(new MongoFindOneAndDelete("films", Doc("{ a: 1 }"), Doc("{ sort: { b: -1 } }")), Command("db.films.findOneAndDelete({ a: 1 }, { sort: { b: -1 } })"));
        }

        // The older names mean the same.
        [Theory]
        [InlineData("returnNewDocument: true", "after")]
        [InlineData("returnNewDocument: false", "before")]
        [InlineData("returnOriginal: false", "after")]
        [InlineData("returnOriginal: true", "before")]
        [InlineData("returnDocument: 'before'", "before")]
        public void Which_document_comes_back(string option, string expected)
            => Assert.Equal(new BsonDocument("returnDocument", expected), Command<MongoFindOneAndUpdate>($"db.films.findOneAndUpdate({{}}, {{ $set: {{ a: 1 }} }}, {{ {option} }})").Options);

        [Fact]
        public void Indexes_and_collections()
        {
            Assert.Equal(new MongoCreateIndex("films", Doc("{ year: -1, title: 1, loc: '2dsphere' }"), Doc("{ unique: true, name: 'x', expireAfterSeconds: 60, partialFilterExpression: { a: 1 } }")),
                Command("db.films.createIndex({ year: -1, title: 1, loc: '2dsphere' }, { unique: true, name: 'x', background: true, expireAfterSeconds: 60, partialFilterExpression: { a: 1 } })"));
            Assert.Equal(new MongoDropIndex("films", "year_1"), Command("db.films.dropIndex('year_1')"));
            Assert.Equal(new MongoDropIndex("films", Doc("{ year: 1 }")), Command("db.films.dropIndex({ year: 1 })"));
            Assert.Equal(new MongoDropCollection("films"), Command("db.films.drop()"));
            Assert.Equal(new MongoRenameCollection("films", "movies"), Command("db.films.renameCollection('movies')"));
            Assert.Equal(new MongoCreateCollection("films", []), Command("db.createCollection('films')"));
            Assert.Equal(new MongoCreateCollection("films", Doc("{ collation: { locale: 'en' } }")), Command("db.createCollection('films', { collation: { locale: 'en' } })"));
            var view = Command<MongoCreateView>("db.createView('new_films', 'films', [{ $match: { a: 1 } }])");
            Assert.Equal(("new_films", "films"), (view.Name, view.Source));
            Assert.Equal(Docs("{ $match: { a: 1 } }"), view.Pipeline);
        }

        [Theory]
        [InlineData("db.films.drop()", "films")]
        [InlineData("db . films . drop ( )", "films")]
        [InlineData("db.system.profile.drop()", "system.profile")]
        [InlineData("db.getCollection('my films').drop()", "my films")]
        [InlineData("db.getCollection(\"a\").b.drop()", "a.b")]
        [InlineData("db[\"my-films\"].drop()", "my-films")]
        [InlineData("db.a['b c'].d.drop()", "a.b c.d")]
        [InlineData("db.stats.drop()", "stats")]
        [InlineData("db.find.drop()", "find")]
        [InlineData("db.getCollection.drop()", "getCollection")]
        [InlineData("db._x1.drop()", "_x1")]
        [InlineData("db.überblick.drop()", "überblick")]
        [InlineData("db.true.drop()", "true")]
        public void The_name_of_a_collection(string text, string name) => Assert.Equal(name, Command<MongoDropCollection>(text).Collection);

        [Theory]
        [InlineData("db.films.find()", false)]
        [InlineData("db.films.findOne()", false)]
        [InlineData("db.films.find().explain('executionStats')", false)]
        [InlineData("db.films.countDocuments()", false)]
        [InlineData("db.films.count()", false)]
        [InlineData("db.films.distinct('a')", false)]
        [InlineData("db.films.getIndexes()", false)]
        [InlineData("db.getCollectionNames()", false)]
        [InlineData("db.getCollectionInfos()", false)]
        [InlineData("db.stats()", false)]
        [InlineData("db.films.aggregate([{ $match: { a: '$out' } }, { $project: { out: 1 } }, { $replaceWith: { $mergeObjects: ['$a'] } }])", false)]
        [InlineData("db.films.aggregate([{ $match: {} }, { $out: 'x' }])", true)]
        [InlineData("db.films.aggregate({ $merge: { into: 'x' } })", true)]
        [InlineData("db.films.aggregate([{ '\\x24out': 'x' }])", true)]
        [InlineData("db.films.aggregate([{ $match: {}, $out: 'x' }])", true)]
        [InlineData("db.films.aggregate([{ $facet: { a: [{ $merge: 'x' }] } }])", true)]
        [InlineData("db.films.aggregate([{ $lookup: { from: 'a', pipeline: [{ $out: 'x' }], as: 'b' } }])", true)]
        [InlineData("db.films.aggregate([{ $out: 'x' }]).explain()", true)]
        [InlineData("db.films.insertOne({})", true)]
        [InlineData("db.films.insertMany([{}])", true)]
        [InlineData("db.films.updateOne({}, { $set: { a: 1 } })", true)]
        [InlineData("db.films.updateMany({}, { $set: { a: 1 } })", true)]
        [InlineData("db.films.replaceOne({}, {})", true)]
        [InlineData("db.films.deleteOne({})", true)]
        [InlineData("db.films.deleteMany({})", true)]
        [InlineData("db.films.findOneAndUpdate({}, { $set: { a: 1 } })", true)]
        [InlineData("db.films.findOneAndReplace({}, {})", true)]
        [InlineData("db.films.findOneAndDelete({})", true)]
        [InlineData("db.films.createIndex({ a: 1 })", true)]
        [InlineData("db.films.dropIndex('a_1')", true)]
        [InlineData("db.films.drop()", true)]
        [InlineData("db.films.renameCollection('x')", true)]
        [InlineData("db.createCollection('x')", true)]
        [InlineData("db.createView('x', 'films', [])", true)]
        public void Whether_it_writes_is_known_before_it_runs(string text, bool writes)
        {
            var command = Command(text);

            Assert.Equal(writes, command.Writes);
            // An explained $out empties its collection on FerretDB.
            Assert.Equal(command is MongoCreateView or MongoAggregate { Writes: true, Explain: not null }, command.FerretDbRefusal is not null);
        }

        // FerretDB leaves the collation of these out without a word. It refuses it by itself in an update, a delete and an index.
        [Theory]
        [InlineData("db.films.aggregate([{ $out: 'x' }], { collation: { locale: 'en' } })", true)]
        [InlineData("db.films.aggregate([{ $merge: 'x' }], { collation: { locale: 'en' } })", true)]
        [InlineData("db.createCollection('x', { collation: { locale: 'en' } })", true)]
        [InlineData("db.films.aggregate([{ $limit: 1 }], { collation: { locale: 'en' } })", false)]
        [InlineData("db.films.aggregate([{ $limit: 1 }]).explain()", false)]
        [InlineData("db.films.updateMany({}, { $set: { a: 1 } }, { collation: { locale: 'en' } })", false)]
        public void What_FerretDB_must_not_get(string text, bool isRefused) => Assert.Equal(isRefused, Command(text).FerretDbRefusal is not null);

        // A new command changes the number here, and belongs into the table above.
        [Fact]
        public void Every_command_reads_or_writes()
        {
            var commands = typeof(MongoCommand).Assembly.GetTypes().Where(type => type.IsSubclassOf(typeof(MongoCommand)) && !type.IsAbstract).ToList();

            Assert.Equal(23, commands.Count);
            Assert.All(commands, type => Assert.True(type == typeof(MongoAggregate) || type.IsSubclassOf(typeof(MongoRead)) || type.IsSubclassOf(typeof(MongoWrite)), type.Name));
        }
    }
}
