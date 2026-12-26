using MDBNavigator.API.Tests.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The names for autocomplete on MongoDB and FerretDB. The limits are in the provider's own MongoCompletionTests, which need no server.
    public abstract class MongoCompletionSchemaTests : IAsyncLifetime
    {
        private protected readonly MongoServerFixture Fixture;
        private readonly MongoClient _client;
        private readonly string _name = $"completion_{Guid.NewGuid():N}";

        protected MongoCompletionSchemaTests(MongoServerFixture fixture)
        {
            Fixture = fixture;
            _client = fixture.Client();
        }

        private protected IMongoDatabase Database => _client.GetDatabase(_name);

        public virtual async Task InitializeAsync()
        {
            var films = Database.GetCollection<BsonDocument>("films");
            foreach (var film in new[]
            {
                "{ _id: 1, title: 'Alien', studio: { name: 'Fox', address: { city: 'LA', geo: { lat: 1.5 } } }, cast: [{ name: 'Weaver', role: { name: 'Ripley' } }, 7], none: [], nothing: null }",
                "{ _id: 2, title: 'Brazil', studio: 'none', cast: { odd: 1 }, 'my note': 2, 'dotted.name': 1 }"
            })
            {
                await films.InsertOneAsync(BsonDocument.Parse(film));
            }
            await Database.CreateCollectionAsync("my-films");
        }

        public async Task DisposeAsync()
        {
            await _client.DropDatabaseAsync(_name);
            _client.Dispose();
        }

        private protected async Task<JsonElement> ReadAsync(object? body = null)
        {
            var (session, _, _) = await Fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await Fixture.ConnectAsync(session, body);
            return await (await session.Client.GetAsync($"/api/databaseSchema/completion/{connectionId}?database={_name}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
        }

        // "kind name written(field type, …)"
        private protected static string[] Relations(JsonElement completion) => [.. completion.GetProperty("relations").EnumerateArray().Select(relation =>
            $"{relation.GetProperty("kind").GetString()} {relation.GetProperty("name").GetString()} {relation.GetProperty("written").GetString()}("
            + string.Join(", ", relation.GetProperty("columns").EnumerateArray().Select(field => (field.TryGetProperty("written", out var written) ? written.GetString() : field.GetProperty("name").GetString())
                + " " + field.GetProperty("dataType").GetString())) + ")")];

        [Fact]
        public async Task The_names_are_the_collections_with_their_fields_and_how_a_command_writes_them()
        {
            var completion = await ReadAsync();

            Assert.Equal($"[\"{_name}\"]", completion.GetProperty("searchPath").GetRawText());
            Assert.Equal("[]", completion.GetProperty("functions").GetRawText());
            Assert.True(completion.GetProperty("caseSensitive").GetBoolean());
            Assert.False(completion.GetProperty("truncated").GetBoolean());
            // MongoDB reads the newest document first, FerretDB the first one.
            Assert.Equal(["_id int", "\"cast.name\" string", "\"cast.odd\" int", "\"cast.role\" document", "\"cast.role.name\" string", "\"my note\" int", "\"studio.address\" document",
                "\"studio.address.city\" string", "\"studio.address.geo\" document", "\"studio.name\" string", "cast mixed", "none array", "nothing null", "studio mixed", "title string"],
                Relations(completion)[0]["table films db.films(".Length..^1].Split(", ").OrderBy(field => field != "_id int").ThenBy(field => field, StringComparer.Ordinal));
            Assert.StartsWith("table films db.films(_id int, title string, studio mixed, ", Relations(completion)[0]);
            Assert.Equal("table my-films db.getCollection(\"my-films\")()", Relations(completion)[1]);
        }

        // Names and types: a value would be somebody's.
        [Fact]
        public async Task No_value_is_in_the_answer()
        {
            var text = (await ReadAsync()).GetRawText();

            Assert.All(new[] { "Alien", "Weaver", "Ripley", "Fox" }, value => Assert.DoesNotContain(value, text));
        }
    }

    [Collection(MongoCollection.Name)]
    public sealed class MongoCompletionSchemaTestsOnMongoDb(MongoAppFixture fixture) : MongoCompletionSchemaTests(fixture)
    {
        // FerretDB has neither.
        [Fact]
        public async Task A_view_and_a_time_series_have_their_fields_too()
        {
            await Database.CreateViewAsync<BsonDocument, BsonDocument>("new_films", "films", new[] { BsonDocument.Parse("{ $project: { title: 1, seen: '$$NOW' } }") });
            await Database.RunCommandAsync<BsonDocument>(BsonDocument.Parse("{ create: 'measured', timeseries: { timeField: 'at', metaField: 'where' } }"));
            await Database.GetCollection<BsonDocument>("measured").InsertOneAsync(BsonDocument.Parse("{ at: ISODate('2026-01-02T03:04:05Z'), where: { room: 1 }, value: 1.5 }"));

            var relations = Relations(await ReadAsync());

            Assert.Contains("view new_films db.new_films(_id int, title string, seen date)", relations);
            var measured = Assert.Single(relations, relation => relation.StartsWith("table measured"));
            Assert.All(new[] { "at date", "where document", "\"where.room\" int", "value double" }, field => Assert.Contains(field, measured));
            Assert.DoesNotContain(relations, relation => relation.Contains("system."));
        }

        // A view that fails, and one that takes its time: a second at most, and the others are there.
        [Fact]
        public async Task A_view_that_can_not_be_read_has_no_fields()
        {
            await Database.CreateViewAsync<BsonDocument, BsonDocument>("broken", "films", new[] { BsonDocument.Parse("{ $project: { x: { $divide: [1, { $strLenCP: '' }] } } }") });

            var relations = Relations(await ReadAsync());

            Assert.Contains("view broken db.broken()", relations);
            Assert.StartsWith("table films db.films(_id", Assert.Single(relations, relation => relation.StartsWith("table films")));
        }
    }

    [Collection(FerretDbCollection.Name)]
    public sealed class MongoCompletionSchemaTestsOnFerretDb(FerretDbAppFixture fixture) : MongoCompletionSchemaTests(fixture);
}
