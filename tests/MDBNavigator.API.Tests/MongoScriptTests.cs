using MDBNavigator.API.Tests.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The scripts of the tree on MongoDB and FerretDB: that the endpoints answer, and that the servers make of a script what it says. The
    // texts themselves are in the provider's unit tests (MongoScriptGeneratorTests).
    public abstract class MongoScriptTests : IAsyncLifetime
    {
        private const string Odd = "it's \"one\"\\n ü-films";

        private protected readonly MongoServerFixture Fixture;
        private readonly MongoClient _client;

        protected MongoScriptTests(MongoServerFixture fixture)
        {
            Fixture = fixture;
            _client = fixture.Client();
            Name = $"script_{Guid.NewGuid():N}";
        }

        // A database of each test's own.
        private protected string Name { get; }

        private protected IMongoDatabase Database => _client.GetDatabase(Name);

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            await _client.DropDatabaseAsync(Name);
            _client.Dispose();
        }

        // query: what comes after the database and the schema, which are the same.
        private protected async Task<string> ScriptAsync(string route, string query = "", HttpStatusCode expected = HttpStatusCode.OK, string? database = null, object? body = null, string? schema = null)
        {
            var (session, _, _) = await Fixture.App.NewUserAsync();
            return await ScriptAsync(session, route, $"&schema={schema ?? database ?? Name}{query}", expected, database ?? Name, body);
        }

        private async Task<string> ScriptAsync(ApiSession session, string route, string query, HttpStatusCode expected, string database, object? body = null)
        {
            using var signedIn = session;
            var connectionId = await Fixture.ConnectAsync(session, body);

            var response = await session.Client.GetAsync($"/api/databaseCommand/{route}/{connectionId}?database={database}{query}").ShouldBeAsync(expected);
            return await response.Content.ReadAsStringAsync();
        }

        // A database here begins with its first document: none of the scripts about databases.
        [Theory]
        [InlineData("createDatabaseScript", "")]
        [InlineData("dropDatabaseScript", "&name=shop")]
        [InlineData("renameDatabaseScript", "&name=shop")]
        public async Task There_are_no_database_scripts(string route, string query)
        {
            await ScriptAsync(route, query, HttpStatusCode.BadRequest);
        }

        private protected static string About(string collection, string? index = null) => $"&table={Uri.EscapeDataString(collection)}{(index is null ? "" : $"&name={Uri.EscapeDataString(index)}")}";

        private protected async Task<QueryRun> CompletedAsync(string text, string? database = null)
        {
            var run = await Fixture.RunAsync(text, database ?? Name);
            Assert.True(run.Finished.GetProperty("status").GetString() == "Completed", $"{run.Finished.GetProperty("error")}\n{text}");
            return run;
        }

        private protected async Task<string[]> NamesAsync() => [.. (await (await Database.ListCollectionNamesAsync()).ToListAsync()).Order(StringComparer.Ordinal)];

        // By name, each with everything the server says about it.
        private protected async Task<string> IndexesAsync(string collection)
            => string.Join('\n', (await (await Database.GetCollection<BsonDocument>(collection).Indexes.ListAsync()).ToListAsync()).OrderBy(index => index["name"].AsString, StringComparer.Ordinal).Select(index => index.ToJson()));

        [Theory]
        [InlineData("tableRecordsScript", "&table=films&recordsNumber=100", "db.films.find({}).limit(100)")]
        [InlineData("tableRecordsScript", "&table=films", "db.films.find({})")]
        [InlineData("countDocumentsScript", "&table=films", "db.films.countDocuments({})")]
        [InlineData("createNewTableScript", "", "db.createCollection(\"my_collection\")")]
        [InlineData("dropTableScript", "&table=films", "db.films.drop()")]
        [InlineData("renameTableScript", "&table=films", "db.films.renameCollection(\"films_new\")")]
        [InlineData("createNewIndexScript", "&table=films", "// 1 is ascending, -1 is descending.\ndb.films.createIndex({ field: 1 }, { unique: false })")]
        [InlineData("dropIndexScript", "&table=films&name=by_year", "db.films.dropIndex(\"by_year\")")]
        [InlineData("dropViewScript", "&name=film_names", "db.film_names.drop()")]
        [InlineData("indexDefinition", "&table=films&name=title_1", "db.films.createIndex({ title: 1 }, { unique: true })")]
        [InlineData("indexDefinition", "&table=films&name=by_year", "db.films.createIndex({ year: -1, title: 1 }, { name: \"by_year\", sparse: true })")]
        [InlineData("indexDefinition", "&table=films&name=ttl", "db.films.createIndex({ seen: 1 }, { name: \"ttl\", expireAfterSeconds: 360000000 })")]
        [InlineData("indexDefinition", "&table=films&name=words", "db.films.createIndex({ title: \"text\" }, { name: \"words\" })")]
        [InlineData("createTableScript", "&table=empty", "db.createCollection(\"empty\")")]
        public async Task Script_endpoints_return_the_script(string route, string query, string expected)
            => Assert.Equal(expected, await ScriptAsync(route, query, database: MongoServerFixture.Database));

        [Fact]
        public async Task A_document_to_insert_has_the_fields_of_the_collection()
        {
            var script = await ScriptAsync("insertTableScript", "&table=films", database: MongoServerFixture.Database);

            // In the order of the newest documents, and on FerretDB of the first ones. year is a text in one and a number in the others.
            string[] ofFirst = ["rating: Double(0)", "tags: []", "studio: {}"];
            string[] ofLast = ["note: \"\"", "seen: ISODate(\"2026-01-01T00:00:00Z\")"];
            string[] others = Fixture.ProductName.StartsWith("FerretDB", StringComparison.Ordinal) ? [.. ofFirst, .. ofLast] : [.. ofLast, .. ofFirst];
            Assert.Equal("// Without an _id the document gets a new ObjectId.\ndb.films.insertOne({\n  title: \"\",\n  year: null, // mixed\n  "
                + string.Join(",\n  ", others) + "\n})", script);
        }

        // Every kind of value a collection can hold, in one document. The reader and the server take what the sample is made of.
        [Fact]
        public async Task A_document_with_every_type_can_be_inserted()
        {
            var script = await ScriptAsync("insertTableScript", "&table=types", database: MongoServerFixture.RunDatabase);

            await CompletedAsync(script);

            var inserted = await Database.GetCollection<BsonDocument>("types").Find(new BsonDocument()).SingleAsync();
            using var client = Fixture.Client();
            var sample = await client.GetDatabase(MongoServerFixture.RunDatabase).GetCollection<BsonDocument>("types").Find(new BsonDocument()).SingleAsync();
            // These have no literal, and get null.
            string[] without = ["undefined", "code", "scoped", "symbol"];
            Assert.Equal(sample.Select(field => $"{field.Name} {(without.Contains(field.Name) ? BsonType.Null : field.Value.BsonType)}"), inserted.Select(field => $"{field.Name} {field.Value.BsonType}"));
        }

        // The three that run at once, on a plain name and on an odd one.
        [Theory]
        [InlineData("many", 100, 250)]
        [InlineData(MongoServerFixture.OddName, 0, 0)]
        public async Task What_runs_at_once_runs(string collection, int first, int all)
        {
            const string Smoke = MongoServerFixture.Database;

            var some = await CompletedAsync(await ScriptAsync("tableRecordsScript", $"{About(collection)}&recordsNumber=100", database: Smoke), Smoke);
            var every = await CompletedAsync(await ScriptAsync("tableRecordsScript", About(collection), database: Smoke), Smoke);
            var count = await CompletedAsync(await ScriptAsync("countDocumentsScript", About(collection), database: Smoke), Smoke);

            Assert.Equal((first, all), (Rows(some), Rows(every)));
            Assert.Equal(all, count.Batches.Single().GetProperty("rows")[0][0].GetInt32());

            static int Rows(QueryRun run) => run.Batches.Sum(batch => batch.GetProperty("rows").GetArrayLength());
        }

        // From an empty database to an empty one with the scripts of the menus, each run as it is.
        [Theory]
        [InlineData("films")]
        [InlineData("stats")]
        [InlineData("line\nend; x // \"")]
        public Task The_scripts_do_what_they_say(string collection) => TryScriptsAsync(collection);

        private protected async Task TryScriptsAsync(string collection)
        {
            await CompletedAsync(await ScriptAsync("createNewTableScript"));
            Assert.Equal(["my_collection"], await NamesAsync());
            await Database.RenameCollectionAsync("my_collection", collection);

            await CompletedAsync(await ScriptAsync("insertTableScript", About(collection)));
            Assert.Equal(1, await Database.GetCollection<BsonDocument>(collection).CountDocumentsAsync("{ field: 'value' }"));

            await CompletedAsync(await ScriptAsync("createNewIndexScript", About(collection)));
            Assert.Contains("\"field_1\"", await IndexesAsync(collection));
            await CompletedAsync(await ScriptAsync("dropIndexScript", About(collection, "field_1")));
            Assert.DoesNotContain("\"field_1\"", await IndexesAsync(collection));

            await CompletedAsync(await ScriptAsync("renameTableScript", About(collection)));
            Assert.Equal([$"{collection}_new"], await NamesAsync());

            await CompletedAsync(await ScriptAsync("dropTableScript", About($"{collection}_new")));
            Assert.Empty(await NamesAsync());
        }

        // The indexes of both servers. What only MongoDB has: below.
        protected virtual IEnumerable<string> Indexes =>
        [
            "{ name: 'a_1', key: { a: 1 } }",
            "{ name: 'odd \"name\"', key: { 'a b': 1, 'c.d': -1 }, unique: true, sparse: true }",
            "{ name: 'some', key: { b: 1 }, partialFilterExpression: { b: { $gt: 5 } } }",
            "{ name: 'soon', key: { at: 1 }, expireAfterSeconds: 3600 }",
            "{ name: 'words', key: { x: 1, title: 'text', text: 'text' }, weights: { title: 5 }, default_language: 'german' }"
        ];

        [Fact]
        public async Task A_collection_and_its_indexes_are_made_again()
        {
            foreach (var index in Indexes)
            {
                await Database.RunCommandAsync<BsonDocument>(new BsonDocument { { "createIndexes", Odd }, { "indexes", new BsonArray { BsonDocument.Parse(index) } } });
            }
            var before = await IndexesAsync(Odd);
            var script = await ScriptAsync("createTableScript", About(Odd));
            var definitions = new List<string>();
            foreach (var index in Indexes)
            {
                definitions.Add(await ScriptAsync("indexDefinition", About(Odd, BsonDocument.Parse(index)["name"].AsString)));
            }
            Assert.DoesNotContain("//", script);

            await Database.DropCollectionAsync(Odd);
            await CompletedAsync(script);
            Assert.Equal(before, await IndexesAsync(Odd));

            // One by one, as the menu of an index gives them.
            await Database.DropCollectionAsync(Odd);
            await CompletedAsync(string.Join('\n', definitions));
            Assert.Equal(before, await IndexesAsync(Odd));
        }

        [Theory]
        [InlineData("createTableScript", "&table=nosuch")]
        [InlineData("insertTableScript", "&table=nosuch")]
        [InlineData("indexDefinition", "&table=nosuch&name=a")]
        [InlineData("indexDefinition", "&table=films&name=nosuch")]
        [InlineData("viewDefinition", "&name=films")]
        public async Task What_does_not_exist_answers_404(string route, string query) => await ScriptAsync(route, query, HttpStatusCode.NotFound, MongoServerFixture.Database);

        [Theory]
        [InlineData("dropTableScript", "&table=a%24b")]
        [InlineData("dropIndexScript", "&table=films")]
        [InlineData("createFunctionScript", "")]
        public async Task A_name_that_cannot_be_answers_400(string route, string query) => await ScriptAsync(route, query, HttpStatusCode.BadRequest, MongoServerFixture.Database);

        [Fact]
        public async Task Another_schema_than_the_database_answers_400() => await ScriptAsync("dropTableScript", "&table=films", HttpStatusCode.BadRequest, MongoServerFixture.Database, schema: "other");

        // As with the SQL types: a guest may look at every script. Running one that writes is refused (MongoGuestWriteTests).
        [Fact]
        public async Task A_guest_gets_the_scripts_that_write()
            => Assert.Equal("db.films.drop()", await ScriptAsync(await Fixture.Demo.NewGuestAsync(), "dropTableScript", "&schema=smoke&table=films", HttpStatusCode.OK, MongoServerFixture.Database));
    }

    [Collection(MongoCollection.Name)]
    public sealed class MongoScriptTestsOnMongoDb : MongoScriptTests
    {
        public MongoScriptTestsOnMongoDb(MongoAppFixture fixture) : base(fixture) { }

        // FerretDB has no hidden index, no place on a sphere, and no collation.
        protected override IEnumerable<string> Indexes => base.Indexes.Concat(
        [
            "{ name: 'hidden', key: { h: 1 }, hidden: true }",
            "{ name: 'place', key: { place: '2dsphere' } }",
            "{ name: 'flat', key: { flat: '2d' }, bits: 20, min: -90.5, max: 90 }",
            "{ name: 'all', key: { '$**': 1 }, wildcardProjection: { a: 1, _id: 0 } }",
            "{ name: 'hashed', key: { h: 'hashed' } }",
            "{ name: 'german', key: { g: 1 }, collation: { locale: 'de', strength: 2 } }"
        ]);

        // FerretDB makes such a collection, and refuses to give one such a name.
        [Theory]
        [InlineData("fs.files")]
        [InlineData("a.\"b\"); db.x.drop() //")]
        public Task The_scripts_do_what_they_say_with_a_dot_in_the_name(string collection) => TryScriptsAsync(collection);

        // An index without a collation of its own takes the collection's; one that had none has to say so.
        [Fact]
        public async Task A_collection_with_a_collation_is_made_again()
        {
            await Database.CreateCollectionAsync("films", new CreateCollectionOptions { Collation = new Collation("de", strength: CollationStrength.Secondary) });
            await Database.RunCommandAsync<BsonDocument>(BsonDocument.Parse("{ createIndexes: 'films', indexes: [{ name: 'a_1', key: { a: 1 } }, { name: 'b_1', key: { b: 1 }, collation: { locale: 'simple' } }] }"));
            var before = await IndexesAsync("films");
            var script = await ScriptAsync("createTableScript", "&table=films");

            await Database.DropCollectionAsync("films");
            await CompletedAsync(script);

            Assert.Equal(before, await IndexesAsync("films"));
            Assert.Equal(2, before.Split("\"locale\" : \"de\"").Length - 1);
        }

        [Fact]
        public async Task What_a_script_leaves_out_is_named()
        {
            await Database.CreateCollectionAsync("films", new CreateCollectionOptions { Capped = true, MaxSize = 4096 });

            Assert.Equal("// Not in this script, because createCollection can't set it here: capped, size.\ndb.createCollection(\"films\")", await ScriptAsync("createTableScript", "&table=films"));
        }

        [Fact]
        public async Task A_view_is_made_again()
        {
            var stages = new BsonDocument[] { BsonDocument.Parse("{ $match: { year: { $gte: 1980 }, title: /^B/i, at: { $lt: ISODate('2006-01-01T00:00:00Z') } } }"), new("$limit", 5L) };
            await Database.CreateViewAsync("my view", "films", new BsonDocumentStagePipelineDefinition<BsonDocument, BsonDocument>(stages));
            var before = await DescriptionAsync();
            var script = await ScriptAsync("viewDefinition", "&name=my%20view");

            // As the comment in the script says.
            Assert.StartsWith("// To change this view, drop it first:\n// db.getCollection(\"my view\").drop()\ndb.createView(\"my view\", \"films\", [\n", script);
            await CompletedAsync(await ScriptAsync("dropViewScript", "&name=my%20view"));
            Assert.DoesNotContain("my view", await NamesAsync());
            await CompletedAsync(script);

            Assert.Equal(before, await DescriptionAsync());

            async Task<string> DescriptionAsync()
                => (await (await Database.ListCollectionsAsync(new ListCollectionsOptions { Filter = "{ name: 'my view' }" })).SingleAsync())["options"].ToJson();
        }

        [Fact]
        public async Task A_new_view_is_made()
        {
            await CompletedAsync(await ScriptAsync("createViewScript"));

            Assert.Contains("my_view", await NamesAsync());
        }

        // smoke_one may read one collection, and not list its indexes. FerretDB has no such users.
        [Fact]
        public async Task What_the_user_may_not_see_is_said()
        {
            var one = Fixture.ConnectBody(MongoAppFixture.OneUser, MongoAppFixture.UserPassword);

            var script = await ScriptAsync("createTableScript", "&table=films", database: MongoServerFixture.Database, body: one);

            Assert.Equal("// You may not see the options of this collection, so they are missing here.\ndb.createCollection(\"films\")\n// You may not see the indexes of this collection, so they are missing here.", script);
        }
    }

    [Collection(FerretDbCollection.Name)]
    public sealed class MongoScriptTestsOnFerretDb : MongoScriptTests
    {
        public MongoScriptTestsOnFerretDb(FerretDbAppFixture fixture) : base(fixture) { }

        [Fact]
        public async Task It_has_no_views()
        {
            Assert.Equal("// FerretDB has no views.", await ScriptAsync("createViewScript"));
        }
    }
}
