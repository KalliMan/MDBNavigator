using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Workbench.Infrastructure.Assistant;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The AI assistant on MongoDB and FerretDB: what it sends, and what it says about an answer that the app can't read. The network of the AI
    // provider is a fake. As SqliteAssistantTests, with an app of its own.
    public abstract class MongoAssistantTests : IAsyncLifetime
    {
        protected readonly MongoServerFixture _fixture;
        private readonly FakeAssistantHandler _handler = new();
        private readonly ApiFactory _factory;
        protected readonly MongoClient _client;
        protected readonly string _name = $"assistant_{Guid.NewGuid():N}";

        protected MongoAssistantTests(MongoServerFixture fixture)
        {
            _fixture = fixture;
            _client = fixture.Client();
            _factory = new ApiFactory(new Dictionary<string, string>
            {
                ["Assistant:Providers:0:Name"] = "Primary",
                ["Assistant:Providers:0:BaseUrl"] = $"https://{FakeAssistantHandler.PrimaryHost}/v1",
                ["Assistant:Providers:0:Model"] = "m1",
                ["Assistant:Providers:0:ApiKey"] = "k1",
                // Every test asks once, as a user of its own.
                ["Assistant:RequestsPerUserPerDay"] = "1",
            }, services => services.AddHttpClient(OpenAiCompatibleAssistantClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _handler));
        }

        public async Task InitializeAsync()
        {
            var database = _client.GetDatabase(_name);
            await database.GetCollection<BsonDocument>("people").InsertOneAsync(new BsonDocument
            {
                { "_id", 1 }, { "name", "Ada Secret" }, { "address", new BsonDocument("city", "Hiddenville") }, { "created", new BsonDateTime(DateTime.UtcNow.AddDays(-2)) },
                { "+1 555 0100", 5 }
            });
            await database.CreateCollectionAsync("my-films");
        }

        public async Task DisposeAsync()
        {
            await _client.DropDatabaseAsync(_name);
            _client.Dispose();
            await _factory.DisposeAsync();
            // The pool still holds the app's own file open.
            SqliteConnection.ClearAllPools();
            File.Delete(_factory.AppDbPath);
        }

        protected async Task<(string System, string User, JsonElement Answer)> AskAsync(string reply, string task, string? question = null, string? sql = null, string? error = null)
        {
            _handler.Answer(FakeAssistantHandler.PrimaryHost, reply);
            using var client = await SqliteAppFixture.NewUserAsync(_factory);
            var connected = await (await client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var answer = await (await client.PostAsJsonAsync($"/api/assistant/{connected.GetProperty("connectionId").GetString()}", new { database = _name, task, question, sql, error })
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            // Also for an answer that can't be read: a second request would cost the user another of the day's.
            var sent = Assert.Single(_handler.Requests);
            return (sent.Body.GetProperty("messages")[0].GetProperty("content").GetString() ?? "", sent.UserMessage, answer);
        }

        [Fact]
        public async Task Write_sends_the_names_and_types_and_no_value()
        {
            var (system, user, answer) = await AskAsync("```js\ndb.people.find({ \"address.city\": \"Rome\" })\n```\nPeople in Rome.", "Write", question: "people in Rome");

            Assert.Equal("db.people.find({ \"address.city\": \"Rome\" })", answer.GetProperty("sql").GetString());
            Assert.Equal("People in Rome.", answer.GetProperty("text").GetString());
            Assert.False(answer.TryGetProperty("problem", out _));
            Assert.Contains($"The database is {_fixture.ProductName}; write commands as for mongosh", system);
            Assert.Contains("findOneAndUpdate(filter, update, options)", system);
            Assert.Equal(_fixture.ProductName.StartsWith("FerretDB"), system.Contains("FerretDB has no views"));
            // The whole of it: no document's value, and not the name that is one.
            Assert.Equal($"""
                Schema:
                database: {_name}
                collection db.people: _id int, name string, address document, address.city string, created date; more fields without a plain name
                collection db.getCollection("my-films") (no documents)

                Request:
                people in Rome
                """, user, ignoreLineEndingDifferences: true);
        }

        [Fact]
        public async Task An_answer_that_can_not_run_comes_with_the_reason()
        {
            var (_, _, answer) = await AskAsync("```js\nconst people = db.people.find();\npeople.forEach(p => print(p.name));\n```", "Write", question: "print all names");

            Assert.StartsWith("const people", answer.GetProperty("sql").GetString());
            Assert.StartsWith("Line 1: Only commands that begin with \"db.\" are read", answer.GetProperty("problem").GetString());
        }

        [Fact]
        public async Task Fix_sends_the_commands_and_the_error()
        {
            var (system, user, answer) = await AskAsync("```js\ndb.people.find({ name: 1 })\n```", "Fix", sql: "db.people.fnd({ name: 1 })", error: "A collection has no method \"fnd\" here.");

            Assert.Contains($"from {_fixture.ProductName} or from the app", system);
            Assert.EndsWith("Commands:\ndb.people.fnd({ name: 1 })\n\nError:\nA collection has no method \"fnd\" here.", user.ReplaceLineEndings("\n"));
            Assert.False(answer.TryGetProperty("problem", out _));
        }

        // Its text is no command, and may name one that isn't there.
        [Fact]
        public async Task Explain_has_no_problem()
        {
            var (_, _, answer) = await AskAsync("It drops the collection.", "Explain", sql: "db.people.drop()");

            Assert.Equal("It drops the collection.", answer.GetProperty("text").GetString());
            Assert.False(answer.TryGetProperty("problem", out _));
        }

        [Fact]
        public async Task ExplainPlan_is_refused_before_anything_is_sent_or_counted()
        {
            using var client = await SqliteAppFixture.NewUserAsync(_factory);
            var connected = await (await client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var url = $"/api/assistant/{connected.GetProperty("connectionId").GetString()}";

            var refused = await client.PostAsJsonAsync(url, new { database = _name, task = "ExplainPlan", sql = "db.people.find()", plan = "COLLSCAN people" })
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("This database has no query plans here.", await refused.ErrorMessageAsync());
            Assert.Empty(_handler.Requests);
            // The only one of the day is still there.
            _handler.Answer(FakeAssistantHandler.PrimaryHost, "It reads the people.");
            await client.PostAsJsonAsync(url, new { database = _name, task = "Explain", sql = "db.people.find()" }).ShouldBeAsync(HttpStatusCode.OK);
        }

        // The rules tell the model to write it like this.
        [Fact]
        public async Task The_example_with_a_time_that_depends_on_now_finds_something()
        {
            var run = await _fixture.RunAsync($"db.people.find({Providers.MongoDb.MongoCommandLanguage.LastWeek}).count()", _name);

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            Assert.Equal("[[1]]", run.Batches[0].GetProperty("rows").GetRawText());
        }
    }

    [Collection(MongoCollection.Name)]
    public sealed class MongoAssistantTestsOnMongoDb(MongoAppFixture fixture) : MongoAssistantTests(fixture)
    {
        // The error as the browser gets it, and as it goes on from there. FerretDB has no such rules.
        [Fact]
        public async Task Fix_does_not_send_the_values_of_a_document_that_breaks_the_rules()
        {
            var rules = new BsonDocument { { "collMod", "people" }, { "validator", BsonDocument.Parse("{ $jsonSchema: { properties: { name: { pattern: '^x' } } } }") } };
            await _client.GetDatabase(_name).RunCommandAsync<BsonDocument>(rules);
            const string Script = "db.people.updateMany({}, { $set: { checked: true } })";
            var error = (await _fixture.RunAsync(Script, _name)).Finished.GetProperty("error").GetString()!;
            Assert.Contains("Ada Secret", error);

            var (_, user, _) = await AskAsync("```js\ndb.people.find({})\n```", "Fix", sql: Script, error: error);

            Assert.Contains("Error:\nDocument failed validation", user);
            Assert.Contains("\nHINT: ", user);
            Assert.DoesNotContain("Ada", user);
        }
    }

    [Collection(FerretDbCollection.Name)]
    public sealed class MongoAssistantTestsOnFerretDb(FerretDbAppFixture fixture) : MongoAssistantTests(fixture);
}
