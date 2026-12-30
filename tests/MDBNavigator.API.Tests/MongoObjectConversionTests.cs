using MDBNavigator.API.Tests.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Net;
using System.Net.Http.Json;
using static MDBNavigator.API.Tests.Infrastructure.ConversionCalls;

namespace MDBNavigator.API.Tests
{
    // Convert to… between MongoDB and PostgreSQL. The network of the AI providers is a fake; the PostgreSQL is AssistantAppFixture's.
    [Collection(MongoCollection.Name)]
    public sealed class MongoObjectConversionTests : IClassFixture<AssistantAppFixture>
    {
        private readonly MongoAppFixture _fixture;
        private readonly AssistantAppFixture _app;

        public MongoObjectConversionTests(MongoAppFixture fixture, AssistantAppFixture app)
        {
            _fixture = fixture;
            _app = app;
            _app.Handler.Reset();
        }

        [Fact]
        public async Task A_view_goes_both_ways()
        {
            var (session, _, _) = await _app.NewUserAsync();
            using var signedIn = session;
            var mongo = await _fixture.ConnectAsync(session);
            var pg = await session.ConnectAsync();
            var view = new Place(mongo, MongoServerFixture.Database, MongoServerFixture.Database, MongoAppFixture.View);
            var postgres = new Place(pg, AppFixture.Database, "public", "from_mongo");

            Answer(_app.Handler, "CREATE VIEW v AS SELECT id, name FROM smoke_items");
            var toPg = await PostAsync(session.Client, "convert", Body(view, postgres, "View"));
            Assert.Equal("CREATE VIEW \"public\".\"from_mongo\" AS SELECT id, name FROM smoke_items", toPg.Text("statement"));
            var message = _app.Handler.Requests[^1].UserMessage;
            Assert.Contains($"db.createView(\"{MongoAppFixture.View}\", \"films\"", message);
            Assert.DoesNotContain("//", message);

            _app.Handler.Answer(FakeAssistantHandler.PrimaryHost, () => FakeAssistantHandler.Completion(
                "```js\ndb.createView(\"x\", \"films\", [{ $project: { title: 1 } }])\n```\nCHECKS:\n- None\nEND OF ANSWER", "stop"));
            var toMongo = await PostAsync(session.Client, "convert", Body(postgres with { Name = "smoke_items_view" }, view with { Name = "from_pg" }, "View"));
            Assert.StartsWith("db.createView(\"from_pg\", \"films\"", toMongo.Text("statement"));
            Assert.StartsWith("// Converted from PostgreSQL by Primary.", toMongo.Text("script"));
            Assert.Contains("db.createView(\"name\", \"source collection\", [stages])", _app.Handler.Requests[^1].Body.GetProperty("messages")[0].GetProperty("content").GetString());

            var taken = await PostAsync(session.Client, "check", Body(postgres with { Name = "smoke_items_view" }, view, "View"));
            Assert.Equal("view", taken.Text("existingKind"));
            Assert.Equal("MongoDB can't replace a view. Drop it first, or use another name.", taken.Text("whyNotReplace"));
        }

        [Fact]
        public async Task Create_makes_a_view_and_never_replaces_one()
        {
            var (session, _, _) = await _app.NewUserAsync();
            using var signedIn = session;
            var name = $"conv_{Guid.NewGuid():N}";
            using var client = _fixture.Client();
            var database = client.GetDatabase(name);
            try
            {
                await database.GetCollection<BsonDocument>("films").InsertOneAsync(BsonDocument.Parse("{ title: 'Alien', year: 1979 }"));
                var view = new Place(await _fixture.ConnectAsync(session), name, name, "made");

                (await CreateAsync(session.Client, view, "View", "db.createView(\"x\", \"films\", [{ $project: { _id: 0, title: 1 } }])")).ShouldBeCreated();
                Assert.Equal("{ \"title\" : \"Alien\" }", (await database.GetCollection<BsonDocument>("made").Find("{}").SingleAsync()).ToString());

                const string Other = "db.createView(\"x\", \"films\", [])";
                (await CreateAsync(session.Client, view, "View", Other)).ShouldHaveFailed("already exists");
                (await CreateAsync(session.Client, view, "View", Other, replace: true)).ShouldHaveFailed("MongoDB can't replace a view.");
                await session.Client.PostAsJsonAsync("/api/objectConversion/create", CreateBody(view with { Name = "two" }, "View", Other + "; db.films.drop()"))
                    .ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.Equal(1, await database.GetCollection<BsonDocument>("films").CountDocumentsAsync("{}"));
            }
            finally
            {
                await client.DropDatabaseAsync(name);
            }
        }
    }

    // FerretDB has no views, so nothing goes there and nothing is sent.
    [Collection(FerretDbCollection.Name)]
    public sealed class FerretDbObjectConversionTests : IClassFixture<AssistantAppFixture>
    {
        private readonly FerretDbAppFixture _fixture;
        private readonly AssistantAppFixture _app;

        public FerretDbObjectConversionTests(FerretDbAppFixture fixture, AssistantAppFixture app)
        {
            _fixture = fixture;
            _app = app;
            _app.Handler.Reset();
        }

        [Fact]
        public async Task FerretDb_as_a_target_sends_nothing()
        {
            var (session, _, _) = await _app.NewUserAsync();
            using var signedIn = session;
            var ferret = await _fixture.ConnectAsync(session);
            var pg = await session.ConnectAsync();
            var source = new Place(pg, AppFixture.Database, "public", "smoke_items_view");
            var target = new Place(ferret, MongoServerFixture.Database, MongoServerFixture.Database, "v");

            var dto = await PostAsync(session.Client, "convert", Body(source, target, "View"));

            Assert.Equal("FerretDB has no views.", dto.Text("notConverted"));
            (await CreateAsync(session.Client, target, "View", "db.createView(\"x\", \"films\", [])")).ShouldHaveFailed("FerretDB has no views.");
            Assert.Empty(_app.Handler.Requests);
        }
    }
}
