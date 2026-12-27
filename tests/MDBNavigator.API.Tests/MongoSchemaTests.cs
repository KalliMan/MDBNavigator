using MDBNavigator.API.Tests.Infrastructure;
using MongoDB.Driver;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The tree's objects on MongoDB and FerretDB; mirrors MySqlSchemaTests. The sample collections come from MongoServerFixture.
    public abstract class MongoSchemaTests
    {
        private readonly MongoServerFixture _fixture;

        protected MongoSchemaTests(MongoServerFixture fixture) => _fixture = fixture;

        private bool IsFerretDb => _fixture.ProductName.StartsWith("FerretDB", StringComparison.Ordinal);

        // A fresh user and connection per fact; returns the body of the GET.
        private protected async Task<JsonElement> GetAsync(Func<string, string> route, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, body);
            return await (await session.Client.GetAsync("/api/databaseSchema/" + route(connectionId)).ShouldBeAsync(expected)).JsonAsync();
        }

        private protected Task<JsonElement> DefinitionAsync(string collection, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
            => GetAsync(id => $"tableDefinition/{id}?database=smoke&schema=smoke&table={Uri.EscapeDataString(collection)}", body, expected);

        private protected async Task<string[]> NamesAsync(string kind, object? body = null, string database = "smoke")
            => (await GetAsync(id => $"{kind}/{id}?database={database}", body)).GetProperty(kind).Strings("name");

        [Fact]
        public async Task The_databases_come_by_name_and_the_servers_own_last()
        {
            var names = (await GetAsync(id => $"databases/{id}")).GetProperty("databases").Strings("name");

            Assert.Equal(["run", "smoke", "wide"], names.Take(3));
            // FerretDB lists none of these.
            Assert.All(names.Skip(3), name => Assert.Contains(name, new[] { "admin", "config", "local" }));
        }

        [Fact]
        public async Task The_collections_come_by_name_with_the_database_as_their_schema()
        {
            var tables = (await GetAsync(id => $"tables/{id}?database=smoke")).GetProperty("tables");

            Assert.Equal(["empty", "films", "many", MongoServerFixture.OddName], tables.Strings("name"));
            Assert.All(tables.Strings("databaseSchema"), schema => Assert.Equal("smoke", schema));
        }

        [Fact]
        public async Task A_long_list_of_collections_is_complete()
            => Assert.Equal(Enumerable.Range(0, MongoServerFixture.WideCollections).Select(i => $"c{i:000}"), await NamesAsync("tables", database: MongoServerFixture.WideDatabase));

        [Fact]
        public async Task A_collection_shows_its_sampled_fields()
        {
            // In the order of the newest documents, and on FerretDB of the first ones.
            string[] ofFirst = ["rating double 1", "tags array 1", "studio document 1"];
            string[] ofLast = ["note string 2", "seen date 1"];
            var definition = await DefinitionAsync("films");

            Assert.Equal(3, definition.GetProperty("sampleSize").GetInt32());
            Assert.Equal(["_id objectId 3", "title string 3", "year mixed 3", .. IsFerretDb ? ofFirst : ofLast, .. IsFerretDb ? ofLast : ofFirst],
                definition.GetProperty("columns").EnumerateArray().Select(field =>
                    $"{field.GetProperty("columnName").GetString()} {field.GetProperty("dataType").GetString()} {field.GetProperty("sampleCount").GetInt32()}"));
            Assert.Equal(JsonValueKind.Null, definition.GetProperty("constraints").ValueKind);
        }

        // FerretDB would read the whole collection for the newest.
        [Fact]
        public async Task The_sample_is_the_newest_hundred_documents_and_on_FerretDB_the_first()
        {
            var definition = await DefinitionAsync("many");

            Assert.Equal(100, definition.GetProperty("sampleSize").GetInt32());
            Assert.Equal(["_id", IsFerretDb ? "early" : "late"], definition.GetProperty("columns").Strings("columnName"));
        }

        [Fact]
        public async Task A_collection_shows_its_indexes()
        {
            var indexes = (await DefinitionAsync("films")).GetProperty("indexes").EnumerateArray()
                .ToDictionary(index => index.GetProperty("indexName").GetString()!, index => $"{index.GetProperty("indexType").GetInt32()} {index.GetProperty("detail").GetString()}");

            Assert.Equal(["_id_", "by_year", "title_1", "ttl", "words"], indexes.Keys.Order(StringComparer.Ordinal));
            Assert.Equal("2 _id: 1", indexes["_id_"]);
            Assert.Equal("1 title: 1", indexes["title_1"]);
            Assert.Equal("0 year: -1, title: 1 (sparse: true)", indexes["by_year"]);
            Assert.Equal("0 seen: 1 (expireAfterSeconds: 360000000)", indexes["ttl"]);
            Assert.StartsWith("0 title: text", indexes["words"]);
        }

        [Theory]
        [InlineData("empty")]
        [InlineData(MongoServerFixture.OddName)]
        public async Task An_empty_collection_has_a_sample_of_none(string collection)
        {
            var definition = await DefinitionAsync(collection);

            Assert.Equal(0, definition.GetProperty("sampleSize").GetInt32());
            Assert.Empty(definition.GetProperty("columns").EnumerateArray());
            Assert.Equal(["_id_"], definition.GetProperty("indexes").Strings("indexName"));
        }

        [Fact]
        public async Task A_collection_that_is_not_there_is_not_found()
            => Assert.Equal("The collection nosuch doesn't exist, or you may not read it.",
                (await DefinitionAsync("nosuch", expected: HttpStatusCode.NotFound)).GetProperty("message").GetString());

        [Fact]
        public async Task A_name_no_database_can_have_is_refused()
            => Assert.Equal("There can't be a MongoDB database named \"a.b\": such a name has no dot and no null character.",
                (await GetAsync(id => $"tables/{id}?database=a.b", expected: HttpStatusCode.BadRequest)).GetProperty("message").GetString());

        [Fact]
        public async Task There_are_no_procedures_and_functions()
        {
            Assert.Empty((await GetAsync(id => $"storedProcedures/{id}?database=smoke")).GetProperty("procedures").EnumerateArray());
            Assert.Empty((await GetAsync(id => $"functions/{id}?database=smoke")).GetProperty("procedures").EnumerateArray());
        }
    }

    [Collection(MongoCollection.Name)]
    public sealed class MongoSchemaTestsOnMongoDb : MongoSchemaTests
    {
        private readonly MongoAppFixture _fixture;

        public MongoSchemaTestsOnMongoDb(MongoAppFixture fixture) : base(fixture) => _fixture = fixture;

        private object As(string user, string? databaseName = null) => _fixture.ConnectBody(user, MongoAppFixture.UserPassword, databaseName);

        // The facts below are about MongoDB only: FerretDB 2.7 turns a view into an empty collection, and gives every user every right.

        [Fact]
        public async Task A_view_shows_its_source_and_pipeline()
        {
            var view = Assert.Single((await GetAsync(id => $"views/{id}?database=smoke")).GetProperty("views").EnumerateArray());

            Assert.Equal(MongoAppFixture.View, view.GetProperty("name").GetString());
            Assert.Equal("films", view.GetProperty("viewOn").GetString());
            Assert.Equal(["{ \"$match\" : { \"year\" : { \"$gt\" : 1980 } } }", "{ \"$project\" : { \"title\" : 1 } }"],
                view.GetProperty("pipeline").EnumerateArray().Select(stage => stage.GetString()));
        }

        // Its server has the collection, because smoke has a view; a command can still read it.
        [Fact]
        public async Task The_collection_that_keeps_the_views_is_not_in_the_tree()
        {
            using var client = _fixture.Client();
            Assert.Contains("system.views", await (await client.GetDatabase(MongoServerFixture.Database).ListCollectionNamesAsync()).ToListAsync());

            Assert.DoesNotContain("system.views", await NamesAsync("tables"));
        }

        [Fact]
        public async Task MongoDBs_other_own_collections_come_last()
        {
            using var client = _fixture.Client();
            var name = $"own_{Guid.NewGuid():N}";
            var database = client.GetDatabase(name);
            await database.CreateCollectionAsync("zoo");
            await database.CreateCollectionAsync("system.profile", new CreateCollectionOptions { Capped = true, MaxSize = 4096 });

            Assert.Equal(["zoo", "system.profile"], (await GetAsync(id => $"tables/{id}?database={name}")).GetProperty("tables").Strings("name"));

            await client.DropDatabaseAsync(name);
        }

        [Fact]
        public async Task A_reader_sees_the_databases_they_may_read_and_no_system_collections()
        {
            Assert.Equal(["smoke"], await NamesOfDatabasesAsync(As(MongoAppFixture.ReaderUser)));
            Assert.Equal(["empty", "films", "many", MongoServerFixture.OddName], await NamesAsync("tables", As(MongoAppFixture.ReaderUser)));
        }

        [Fact]
        public async Task Without_any_right_the_Database_field_is_the_only_database()
        {
            Assert.Empty(await NamesOfDatabasesAsync(As(MongoAppFixture.NothingUser)));
            // Looked up in "admin", which is then the one database.
            Assert.Equal(["admin"], await NamesOfDatabasesAsync(As(MongoAppFixture.NothingUser, "admin")));
        }

        [Fact]
        public async Task A_user_of_one_collection_sees_it_without_its_indexes()
        {
            var one = As(MongoAppFixture.OneUser);

            Assert.Equal(["films"], await NamesAsync("tables", one));
            Assert.Empty(await NamesAsync("views", one));
            var definition = await DefinitionAsync("films", one);
            Assert.Equal(3, definition.GetProperty("sampleSize").GetInt32());
            Assert.Equal(JsonValueKind.Null, definition.GetProperty("indexes").ValueKind);
            await DefinitionAsync("many", one, HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task A_refusal_names_the_command_and_not_its_text()
            => Assert.Equal("not authorized on smoke to execute command listCollections (Unauthorized).",
                (await GetAsync(id => $"tables/{id}?database=smoke", As(MongoAppFixture.NothingUser), HttpStatusCode.BadRequest)).GetProperty("message").GetString());

        private async Task<string[]> NamesOfDatabasesAsync(object body) => (await GetAsync(id => $"databases/{id}", body)).GetProperty("databases").Strings("name");
    }

    [Collection(FerretDbCollection.Name)]
    public sealed class MongoSchemaTestsOnFerretDb : MongoSchemaTests
    {
        public MongoSchemaTestsOnFerretDb(FerretDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
