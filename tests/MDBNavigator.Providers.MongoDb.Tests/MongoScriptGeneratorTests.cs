using MDBNavigator.Providers.Abstractions;
using MongoDB.Bson;
using System.Collections.Concurrent;
using static MDBNavigator.Providers.MongoDb.Tests.MongoScriptTesting;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The scripts of the tree's menu, made of what a server says about its collections. The real servers' answers: MongoScriptTests of the
    // API tests.
    [Collection(FakeServerCollection.Name)]
    public class MongoScriptGeneratorTests
    {
        private const string Shop = "shop";

        // The templates: no server is asked.
        [Theory]
        [InlineData("films", "db.films")]
        [InlineData("fs.files", "db.fs.files")]
        [InlineData("my \"films\"", "db.getCollection(\"my \\\"films\\\"\")")]
        public async Task A_template_is_a_command_about_the_collection(string collection, string start)
        {
            await using var server = new FakeMongoServer();
            await using var client = await MongoServerTesting.ConnectAsync(server, Shop);
            var scripts = Scripts(client);
            var inName = MongoLiterals.Text(collection)[1..^1];

            Assert.Equal($"{start}.find({{}}).limit(100)", scripts.GetTopNTableRecordsScript(Shop, collection, 100));
            Assert.All(new int?[] { null, 0, -1 }, all => Assert.Equal($"{start}.find({{}})", scripts.GetTopNTableRecordsScript(Shop, collection, all)));
            Assert.Equal($"{start}.countDocuments({{}})", scripts.GetCountDocumentsScript(Shop, collection));
            Assert.Equal($"{start}.drop()", scripts.GetDropTableScript(Shop, collection));
            Assert.Equal($"{start}.drop()", scripts.GetDropViewScript(Shop, collection));
            Assert.Equal($"{start}.renameCollection(\"{inName}_new\")", scripts.GetRenameCollectionScript(Shop, collection));
            Assert.Equal($"// 1 is ascending, -1 is descending.\n{start}.createIndex({{ field: 1 }}, {{ unique: false }})", scripts.GetCreateNewIndexScript(Shop, collection));
            Assert.Equal($"{start}.dropIndex(\"by \\\"year\\\"\")", scripts.GetDropIndexScript(Shop, collection, "by \"year\""));
            Assert.Equal($"// {MongoScriptGenerator.IdIndex}", scripts.GetDropIndexScript(Shop, collection, "_id_"));
            Assert.DoesNotContain(server.Commands, name => name is "listCollections" or "listIndexes" or "find");
        }

        [Fact]
        public async Task A_new_collection_and_a_new_view_have_names_to_change()
        {
            await using var server = new FakeMongoServer();
            await using var client = await MongoServerTesting.ConnectAsync(server, Shop);

            Assert.Equal("my_collection", Command<MongoCreateCollection>(client.Scripts.GetCreateNewTableScript(Shop)).Name);
            var view = Command<MongoCreateView>(client.Scripts.GetCreateViewScript(Shop));
            Assert.Equal(("my_view", "my_collection", 2), (view.Name, view.Source, view.Pipeline.Count));
        }

        [Fact]
        public async Task Ferretdb_has_no_views()
        {
            await using var server = new FakeMongoServer { BuildInfo = () => new BsonDocument { { "version", "7.0.77" }, { "ferretdb", new BsonDocument("version", "v2.7.0") }, { "ok", 1.0 } }.ToBson() };
            await using var client = await MongoServerTesting.ConnectAsync(server, Shop);

            Assert.Equal("// FerretDB has no views.", client.Scripts.GetCreateViewScript(Shop));
        }

        [Fact]
        public async Task A_name_that_no_server_has_is_the_callers_mistake()
        {
            await using var server = new FakeMongoServer();
            await using var client = await MongoServerTesting.ConnectAsync(server, Shop);
            var scripts = Scripts(client);

            foreach (var name in new[] { "", "a$b", "a\0b" })
            {
                Assert.Equal(MongoCommandReader.BadCollectionName, Assert.Throws<ArgumentException>(() => scripts.GetDropTableScript(Shop, name)).Message);
                await Assert.ThrowsAsync<ArgumentException>(() => scripts.GetCreateTableScript(Shop, name));
                await Assert.ThrowsAsync<ArgumentException>(() => scripts.GetIndexDefinition(Shop, name, "a"));
            }
            // Another database than the request's own.
            Assert.Throws<ArgumentException>(() => scripts.GetCreateNewTableScript("other"));
            Assert.Throws<ArgumentException>(() => scripts.GetCreateViewScript("other"));
            await Assert.ThrowsAsync<ArgumentException>(() => scripts.GetInsertTableScript("other", "films"));
            Assert.Throws<FeatureNotAvailableException>(() => scripts.GetCreateFunctionScript(Shop));
        }

        [Fact]
        public async Task A_collection_is_made_with_its_indexes()
        {
            var script = await ScriptOf(Collection("{ collation: { locale: 'en', strength: 2, version: '57.1' } }"), scripts => scripts.GetCreateTableScript(Shop, "films"),
                "{ v: 2, key: { _id: 1 }, name: '_id_', collation: { locale: 'en', strength: 2, version: '57.1' } }",
                "{ v: 2, key: { year: -1.0, 'cast.name': NumberLong(1) }, name: 'year_-1_cast.name_1', collation: { locale: 'en', strength: 2, version: '57.1' } }",
                "{ v: 2, key: { title: 1 }, name: 'by title', unique: 1, sparse: true, expireAfterSeconds: 60.0, background: true }");

            Assert.Equal("""
                db.createCollection("films", { collation: { locale: "en", strength: 2 } })
                db.films.createIndex({ year: -1, "cast.name": 1 }, { collation: { locale: "en", strength: 2 } })
                db.films.createIndex({ title: 1 }, {
                  name: "by title",
                  unique: true,
                  sparse: true,
                  expireAfterSeconds: 60,
                  collation: { locale: "simple" }
                })
                """.ReplaceLineEndings("\n"), script);
            Assert.Equal(3, MongoScript.Read(script).Statements.Count);
        }

        [Fact]
        public async Task What_a_script_leaves_out_is_named()
        {
            var script = await ScriptOf(Collection("{ capped: true, size: 4096, validator: { title: { $exists: true } }, clusteredIndex: { key: { _id: 1 }, unique: true, name: 'mine' } }"),
                scripts => scripts.GetCreateTableScript(Shop, "films"),
                "{ v: 2, key: { _id: 1 }, name: 'mine', unique: true, clustered: true }", "{ v: 2, key: { a: 1 }, name: 'a_1', prepareUnique: true }");

            Assert.Equal("""
                // Not in this script, because createCollection can't set it here: capped, size, validator, clusteredIndex.
                db.createCollection("films")
                // Not in this script, because createIndex can't set it here: prepareUnique.
                db.films.createIndex({ a: 1 })
                """.ReplaceLineEndings("\n"), script);
        }

        // The names of options come from the server. A line end in one must not make a command of what follows.
        [Theory]
        [InlineData('\n')]
        [InlineData('\r')]
        [InlineData((char)0x2028)]
        [InlineData((char)0x2029)]
        public async Task A_line_end_in_an_options_name_does_not_end_the_comment(char lineEnd)
        {
            var script = await ScriptOf(command => Entry(command, "collection", new BsonDocument($"x{lineEnd}db.films.drop()", 1)), scripts => scripts.GetCreateTableScript(Shop, "films"));

            Assert.IsType<MongoCreateCollection>(Assert.Single(MongoScript.Read(script).Statements).Command);
        }

        public static TheoryData<string, string> Indexes => new()
        {
            { "{ key: { year: -1, title: 1 }, name: 'one', sparse: true }", "db.films.createIndex({ year: -1, title: 1 }, { name: \"one\", sparse: true })" },
            { "{ key: { _fts: 'text', _ftsx: 1 }, name: 'one', weights: { title: 1 }, default_language: 'english', language_override: 'language', textIndexVersion: 3 }",
                "db.films.createIndex({ title: \"text\" }, { name: \"one\" })" },
            { "{ key: { a: 1, _fts: 'text', _ftsx: 1, b: -1 }, name: 'one', weights: { text: 1, title: 5 }, default_language: 'german', language_override: 'lang' }",
                "db.films.createIndex({ a: 1, text: \"text\", title: \"text\", b: -1 }, {\n  name: \"one\",\n  weights: { text: 1, title: 5 },\n  default_language: \"german\",\n  language_override: \"lang\"\n})" },
            { "{ key: { '$**': 1 }, name: 'one', wildcardProjection: { a: true, _id: false } }", "db.films.createIndex({ \"$**\": 1 }, { name: \"one\", wildcardProjection: { a: true, _id: false } })" },
            { "{ key: { place: '2d' }, name: 'one', bits: 20.0, min: -90.5, max: 90.0 }", "db.films.createIndex({ place: \"2d\" }, { name: \"one\", bits: 20, min: -90.5, max: 90 })" },
            { "{ key: { place: '2dsphere' }, name: 'one', '2dsphereIndexVersion': 3, hidden: true }", "db.films.createIndex({ place: \"2dsphere\" }, { name: \"one\", hidden: true })" },
            { "{ key: { a: 1 }, name: 'one', partialFilterExpression: { at: { $gt: ISODate('2006-01-01T00:00:00Z') } } }",
                "db.films.createIndex({ a: 1 }, {\n  name: \"one\",\n  partialFilterExpression: { at: { $gt: ISODate(\"2006-01-01T00:00:00Z\") } }\n})" }
        };

        [Theory]
        [MemberData(nameof(Indexes))]
        public async Task An_index_is_made_as_it_was(string index, string expected)
        {
            var script = await ScriptOf(Collection("{}"), scripts => scripts.GetIndexDefinition(Shop, "films", "one"), "{ key: { _id: 1 }, name: '_id_' }", index);

            Assert.Equal(expected, script);
            Command<MongoCreateIndex>(script);
        }

        // Made by an old server, or answered by an odd one: the rest of the script has to be there all the same.
        [Theory]
        [InlineData("null")]
        [InlineData("true")]
        [InlineData("[1]")]
        [InlineData("{ b: 1 }")]
        public async Task An_index_with_an_odd_key_does_not_hide_the_script(string key)
        {
            var script = await ScriptOf(Collection("{}"), scripts => scripts.GetCreateTableScript(Shop, "films"),
                $"{{ key: {{ a: {key} }}, name: 'odd' }}", "{ key: { c: 1 }, name: 'c_1' }");

            Assert.StartsWith("db.createCollection(\"films\")\n", script);
            Assert.Contains("odd", script);
            Assert.EndsWith("db.films.createIndex({ c: 1 })", script);
        }

        [Fact]
        public async Task The_index_on_id_is_the_servers_own()
        {
            const string Id = "{ key: { _id: 1 }, name: '_id_' }";

            Assert.Equal($"// {MongoScriptGenerator.IdIndex}", await ScriptOf(Collection("{}"), scripts => scripts.GetIndexDefinition(Shop, "films", "_id_"), Id));
            var error = await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ScriptOf(Collection("{}"), scripts => scripts.GetIndexDefinition(Shop, "films", "by_year"), Id));
            Assert.Equal("The collection films has no index by_year.", error.Message);
        }

        // Two names that begin with the same thousand characters are told apart by a number, in the tree and here.
        [Fact]
        public async Task An_index_is_found_by_its_name_in_the_tree()
        {
            var name = new string('n', MongoText.MaxLength + 10);

            var script = await ScriptOf(Collection("{}"), scripts => scripts.GetIndexDefinition(Shop, "films", MongoText.Shorten(name) + " (2)"),
                $"{{ key: {{ a: 1 }}, name: '{name}1' }}", $"{{ key: {{ b: 1 }}, name: '{name}2' }}");

            Assert.Equal(name + "2", Command<MongoCreateIndex>(script).Options["name"]);
        }

        [Fact]
        public async Task A_view_is_made_after_its_drop()
        {
            var script = await ScriptOf(View("{ viewOn: 'films', pipeline: [{ $match: { year: { $gt: 2000 } } }, { $project: { title: 1 } }], collation: { locale: 'en' } }"),
                scripts => scripts.GetViewDefinition(Shop, "films"));

            Assert.Equal("""
                // To change this view, drop it first:
                // db.films.drop()
                // Not in this script, because createView can't set it here: collation.
                db.createView("films", "films", [
                  { $match: { year: { $gt: 2000 } } },
                  { $project: { title: 1 } }
                ])
                """.ReplaceLineEndings("\n"), script);
            Assert.Equal(2, Command<MongoCreateView>(script).Pipeline.Count);
        }

        public static TheoryData<BsonDocument, string> StagesNotTaken => new()
        {
            { new("$addFields", new BsonDocument("a", new BsonDocument("$function", new BsonDocument("lang", "js")))), "$function" },
            { new("$match", new BsonDocument("a", new BsonDocument("$literal", new BsonDocument("$date", "x")))), "$date" },
            // Written in this form it is an ObjectId, and no longer the document it is.
            { new("$match", new BsonDocument("a", new BsonDocument("$literal", new BsonDocument("$oid", "0123456789abcdef01234567")))), "a field in it has a name that means something else" }
        };

        // Still there to read, and to take to mongosh.
        [Theory]
        [MemberData(nameof(StagesNotTaken))]
        public async Task A_view_that_the_reader_would_not_make_is_a_comment(BsonDocument stage, string reason)
        {
            var script = await ScriptOf(command => Entry(command, "view", new BsonDocument { { "viewOn", "films" }, { "pipeline", new BsonArray { stage } } }), scripts => scripts.GetViewDefinition(Shop, "films"));

            Assert.All(script.Split('\n'), line => Assert.StartsWith("//", line));
            Assert.Contains("// This can't be run here: ", script);
            Assert.Contains(reason, script);
            Assert.Contains("\n// db.createView(\"films\", \"films\", [\n//   {", script);
        }

        [Fact]
        public async Task A_script_that_would_be_too_long_says_so()
        {
            var stage = new BsonDocument("$match", new BsonDocument("a", new string('x', 1_000)));

            var script = await ScriptOf(command => Entry(command, "view", new BsonDocument { { "viewOn", "films" }, { "pipeline", new BsonArray(Enumerable.Repeat(stage, 1_100)) } }),
                scripts => scripts.GetViewDefinition(Shop, "films"));

            Assert.EndsWith("\n// The rest is too long for a script here.", script);
            Assert.InRange(script.Length, 1, 200);
        }

        [Fact]
        public async Task A_document_to_insert_has_the_fields_of_the_sample()
        {
            string[] types = ["string", "int", "long", "double", "decimal", "bool", "date", "objectId", "object", "array", "binData", "regex", "timestamp", "minKey", "maxKey", "null", "javascript", "undefined"];
            var fields = types.Select(type => $"{{ k: 'a {type}', t: '{type}' }}").Prepend("{ k: '_id', t: 'objectId' }");

            var script = await ScriptOf(Sample($"{{ f: [{string.Join(", ", fields)}] }}", "{ f: [{ k: 'a string', t: 'int' }, { k: 'b', t: 'int' }] }"), scripts => scripts.GetInsertTableScript(Shop, "films"));

            Assert.Equal("""
                // Without an _id the document gets a new ObjectId.
                db.films.insertOne({
                  "a string": null, // mixed
                  "a int": 0,
                  "a long": NumberLong("0"),
                  "a double": Double(0),
                  "a decimal": NumberDecimal("0"),
                  "a bool": false,
                  "a date": ISODate("2026-01-01T00:00:00Z"),
                  "a objectId": ObjectId("000000000000000000000000"),
                  "a object": {},
                  "a array": [],
                  "a binData": BinData(0, ""),
                  "a regex": /a/,
                  "a timestamp": Timestamp(0, 0),
                  "a minKey": MinKey(),
                  "a maxKey": MaxKey(),
                  "a null": null,
                  "a javascript": null, // javascript
                  "a undefined": null, // undefined
                  b: 0
                })
                """.ReplaceLineEndings("\n"), script);
            Assert.Equal(19, Command<MongoInsertOne>(script).Document.ElementCount);
        }

        // FerretDB would read the whole collection for the newest ones, for every script and every node of the tree that a guest of the
        // demo opens.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task The_sample_has_the_newest_documents_but_the_first_ones_of_FerretDB(bool isFerretDb)
        {
            var asked = new ConcurrentQueue<BsonDocument>();
            await using var server = new FakeMongoServer
            {
                BuildInfo = () => new BsonDocument { { "version", "8.0.4" }, { "ferretdb", new BsonDocument("version", "v2.7.0"), isFerretDb }, { "ok", 1.0 } }.ToBson(),
                Answer = command =>
                {
                    if (command.GetElement(0).Name != "find")
                    {
                        return FakeMongoServer.Cursor(command, 0, [new BsonDocument { { "name", "films" }, { "type", "collection" }, { "key", new BsonDocument("_id", 1) } }]);
                    }
                    asked.Enqueue(command);
                    return FakeMongoServer.Cursor(command, 0, [BsonDocument.Parse("{ f: [{ k: 'title', t: 'string' }] }")]);
                }
            };
            await using var client = await MongoServerTesting.ConnectAsync(server, Shop);

            Assert.Contains("title: \"\"", await client.Scripts.GetInsertTableScript(Shop, "films").WaitAsync(MongoServerTesting.Limit));
            Assert.Equal(["title"], (await client.Schema.GetTableDefinition(Shop, "films").WaitAsync(MongoServerTesting.Limit)).Columns.Select(column => column.ColumnName));

            Assert.Equal(2, asked.Count);
            Assert.All(asked, command =>
            {
                Assert.Equal(isFerretDb ? null : new BsonDocument("$natural", -1), command.GetValue("sort", null));
                Assert.Equal(100, command["limit"].ToInt32());
            });
        }

        [Fact]
        public async Task An_id_of_another_type_is_asked_for()
        {
            var script = await ScriptOf(Sample("{ f: [{ k: 'title', t: 'string' }, { k: '_id', t: 'int' }] }"), scripts => scripts.GetInsertTableScript(Shop, "films"));

            Assert.Equal("db.films.insertOne({\n  _id: 0, // a value of its own for every document\n  title: \"\"\n})", script);
        }

        [Theory]
        [InlineData("{ f: [{ k: '_id', t: 'objectId' }] }", "// Without an _id the document gets a new ObjectId.\ndb.films.insertOne({})")]
        [InlineData(null, "// This collection is empty, so there are no fields to show.\ndb.films.insertOne({ field: \"value\" })")]
        // A line end in the name of a type, which only a server that wants to harm has.
        [InlineData("{ f: [{ k: 'a', t: 'x\\ndb.films.drop()' }] }", "db.films.insertOne({\n  a: null // unknown\n})")]
        public async Task A_document_without_fields_can_be_inserted_too(string? sample, string expected)
        {
            var script = await ScriptOf(sample is null ? Sample() : Sample(sample), scripts => scripts.GetInsertTableScript(Shop, "films"));

            Assert.Equal(expected, script);
            Command<MongoInsertOne>(script);
        }

        [Fact]
        public async Task Only_a_hundred_fields_are_offered()
        {
            var script = await ScriptOf(Sample($"{{ f: [{string.Join(", ", Enumerable.Range(0, 150).Select(i => $"{{ k: 'f{i}', t: 'int' }}"))}] }}"), scripts => scripts.GetInsertTableScript(Shop, "films"));

            Assert.StartsWith("// Only the first 100 fields are here.\n", script);
            Assert.Equal(100, Command<MongoInsertOne>(script).Document.ElementCount);
        }

        // MongoDB tells whoever may only read a collection its name and its type.
        [Fact]
        public async Task What_the_user_may_not_see_is_said()
        {
            Func<BsonDocument, byte[]> Reader(string type) => command => command.GetElement(0).Name switch
            {
                "listCollections" when command.GetValue("nameOnly", false).ToBoolean() => FakeMongoServer.Cursor(command, 0, [new BsonDocument { { "name", "films" }, { "type", type } }]),
                "listCollections" or "listIndexes" => FakeMongoServer.Error(MongoErrors.Unauthorized, "not authorized"),
                _ => FakeMongoServer.Ok()
            };

            Assert.Equal($"// {MongoScriptGenerator.NoRightToSeeOptions}\ndb.createCollection(\"films\")\n// {MongoScriptGenerator.NoRightToSeeIndexes}",
                await ScriptOf(Reader("collection"), scripts => scripts.GetCreateTableScript(Shop, "films")));
            Assert.Equal($"// {MongoScriptGenerator.NoRightToSeeIndex}", await ScriptOf(Reader("collection"), scripts => scripts.GetIndexDefinition(Shop, "films", "by_year")));
            Assert.Equal($"// {MongoScriptGenerator.NoRightToSeeView}", await ScriptOf(Reader("view"), scripts => scripts.GetViewDefinition(Shop, "films")));
        }

        [Fact]
        public async Task What_is_not_there_is_not_found()
        {
            Func<BsonDocument, byte[]> nothing = command => FakeMongoServer.Cursor(command, 0, []);

            Assert.Equal("The collection films doesn't exist, or you may not read it.", (await NotFound(nothing, scripts => scripts.GetCreateTableScript(Shop, "films"))).Message);
            await NotFound(nothing, scripts => scripts.GetInsertTableScript(Shop, "films"));
            await NotFound(nothing, scripts => scripts.GetIndexDefinition(Shop, "films", "a"));
            Assert.Equal("The view films doesn't exist, or you may not read it.", (await NotFound(Collection("{}"), scripts => scripts.GetViewDefinition(Shop, "films"))).Message);
            // A view isn't a collection.
            await NotFound(View("{ viewOn: 'a', pipeline: [] }"), scripts => scripts.GetCreateTableScript(Shop, "films"));
            await NotFound(View("{ viewOn: 'a', pipeline: [] }"), scripts => scripts.GetInsertTableScript(Shop, "films"));
            await NotFound(View("{ viewOn: 'a', pipeline: [] }"), scripts => scripts.GetIndexDefinition(Shop, "films", "a"));

            static Task<DatabaseObjectNotFoundException> NotFound(Func<BsonDocument, byte[]> answer, Func<ICollectionScriptGenerator, Task<string>> make)
                => Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ScriptOf(answer, make));
        }

        [Theory]
        [InlineData("{ viewOn: 7, pipeline: 'x' }", "{ key: { a: 1 } }")]
        [InlineData("'x'", "{ name: 7, key: { a: 1 } }")]
        [InlineData("{ viewOn: 'a', pipeline: 7, collation: 5 }", "{ name: 'one', key: 7 }")]
        [InlineData("{ viewOn: { $literal: 1 }, pipeline: {} }", "{ name: 'one', key: { _fts: 'text' }, weights: 5 }")]
        public async Task A_description_that_makes_no_sense_breaks_nothing(string options, string index)
        {
            foreach (var type in new[] { "view", "collection" })
            {
                foreach (var make in new Func<ICollectionScriptGenerator, Task<string>>[]
                {
                    scripts => scripts.GetViewDefinition(Shop, "films"), scripts => scripts.GetCreateTableScript(Shop, "films"), scripts => scripts.GetIndexDefinition(Shop, "films", "one"),
                    scripts => scripts.GetInsertTableScript(Shop, "films")
                })
                {
                    var error = await Record.ExceptionAsync(() => ScriptOf(command => Entry(command, type, BsonDocument.Parse($"{{ v: {options} }}")["v"], BsonDocument.Parse(index)), make));

                    Assert.True(error is null or DatabaseObjectNotFoundException or MongoDatabaseException { Message: MongoErrors.Unreadable }, error?.ToString());
                }
            }
        }

        private static ICollectionScriptGenerator Scripts(IDatabaseClient client) => Assert.IsAssignableFrom<ICollectionScriptGenerator>(client.Scripts);

        // The answers to what is asked about "films".
        private static Func<BsonDocument, byte[]> Collection(string options) => command => Entry(command, "collection", BsonDocument.Parse(options));

        private static Func<BsonDocument, byte[]> View(string options) => command => Entry(command, "view", BsonDocument.Parse(options));

        private static byte[] Entry(BsonDocument command, string type, BsonValue options, params BsonDocument[] indexes)
            => FakeMongoServer.Cursor(command, 0, command.GetElement(0).Name == "listCollections" ? [new BsonDocument { { "name", "films" }, { "type", type }, { "options", options } }] : indexes);

        private static Func<BsonDocument, byte[]> Sample(params string[] documents)
            => command => command.GetElement(0).Name == "listCollections" ? Entry(command, "collection", new BsonDocument()) : FakeMongoServer.Cursor(command, 0, documents.Select(BsonDocument.Parse));

        // indexes: what listIndexes answers.
        private static async Task<string> ScriptOf(Func<BsonDocument, byte[]> answer, Func<ICollectionScriptGenerator, Task<string>> make, params string[] indexes)
        {
            await using var server = new FakeMongoServer
            {
                Answer = command => command.GetElement(0).Name == "listIndexes" && indexes.Length > 0 ? FakeMongoServer.Cursor(command, 0, indexes.Select(BsonDocument.Parse)) : answer(command)
            };
            await using var client = await MongoServerTesting.ConnectAsync(server, Shop);
            return await make(Scripts(client)).WaitAsync(MongoServerTesting.Limit);
        }
    }
}
