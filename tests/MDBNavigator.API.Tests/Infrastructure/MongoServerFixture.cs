using MongoDB.Bson;
using MongoDB.Driver;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // What the MongoDB and the FerretDB fixtures share: the sample collections, and the way tests connect. Each server has its own
    // containers and its own collection, so a fact written once runs against both (MongoSchemaTests and the others are abstract, with one
    // sealed class per server). What only MongoDB can do is a fact of its class alone, with a comment that says why.
    // The app comes from an AppFixture, used as it is: that also brings a PostgreSQL container.
    public abstract class MongoServerFixture : IAsyncLifetime
    {
        public const string Database = "smoke";
        // 130 collections: more than one answer of the server holds (101).
        public const string WideDatabase = "wide";
        public const int WideCollections = 130;
        // What the tests of commands read: numbers (20,000 small documents), types (one of every kind of value), large (one document).
        public const string RunDatabase = "run";
        public const int Numbers = 20_000;
        public const string RootUser = "root";
        public const string RootPassword = "Smoke-root-1";
        public const string OddName = "Mixed Case \"q\"/ü";

        public AppFixture App { get; } = new();
        // A second app, with the run limits of LimitsAppFixture, connecting to the same server.
        public LimitsAppFixture Limits { get; } = new();
        // A third one, with the public demo on and this server as its second sample: guests may not write.
        public DemoMongoAppFixture Demo { get; private set; } = null!;
        public string Host { get; private set; } = "";
        public int Port { get; private set; }

        // "MongoDB 8.0" or "FerretDB 2.7".
        public abstract string ProductName { get; }

        protected abstract Task<(string Host, int Port)> StartServerAsync();
        protected abstract Task StopServerAsync();

        // What only this server can have, made after the sample collections.
        protected virtual Task SeedOwnAsync(IMongoClient client) => Task.CompletedTask;

        public async Task InitializeAsync()
        {
            var server = StartServerAsync();
            await Task.WhenAll(server, App.InitializeAsync(), Limits.InitializeAsync());
            (Host, Port) = await server;
            // Its settings name the server, so only now.
            Demo = new DemoMongoAppFixture(Host, Port);
            await Demo.InitializeAsync();
            using var client = Client();
            await SeedAsync(client);
            await SeedOwnAsync(client);
        }

        public async Task DisposeAsync()
        {
            if (Demo is not null)
            {
                await Demo.DisposeAsync();
            }
            await Limits.DisposeAsync();
            await App.DisposeAsync();
            await StopServerAsync();
        }

        // Straight to the server, for what a test must set up or check outside the app.
        public MongoClient Client(string userName = RootUser, string password = RootPassword) => new(new MongoClientSettings
        {
            Server = new MongoServerAddress(Host, Port),
            DirectConnection = true,
            Credential = MongoCredential.CreateCredential("admin", userName, password)
        });

        // Read-only for the tests: nobody changes these collections.
        private static async Task SeedAsync(MongoClient client)
        {
            var smoke = client.GetDatabase(Database);
            var films = smoke.GetCollection<BsonDocument>("films");
            // One after another: the tree reads the newest first, on FerretDB the oldest.
            foreach (var film in new[]
            {
                "{ title: 'Alien', year: 1979, rating: 8.5, tags: ['space'], studio: { name: 'Fox' } }",
                "{ title: 'Brazil', year: '1985', note: null }",
                "{ title: 'Cube', year: 1997, note: 'x', seen: ISODate('2026-01-02T03:04:05Z') }"
            })
            {
                await films.InsertOneAsync(BsonDocument.Parse(film));
            }
            await smoke.RunCommandAsync<BsonDocument>(BsonDocument.Parse("""
                { createIndexes: 'films', indexes: [
                    { name: 'title_1', key: { title: 1 }, unique: true },
                    { name: 'by_year', key: { year: -1, title: 1 }, sparse: true },
                    { name: 'ttl', key: { seen: 1 }, expireAfterSeconds: 360000000 },
                    { name: 'words', key: { title: 'text' } } ] }
                """));
            // 250 documents: the first 150 have "early", the last 100 "late".
            var many = smoke.GetCollection<BsonDocument>("many");
            await many.InsertManyAsync(Enumerable.Range(0, 250).Select(i => new BsonDocument { { "_id", i }, { i < 150 ? "early" : "late", i } }));
            await smoke.CreateCollectionAsync("empty");
            await smoke.CreateCollectionAsync(OddName);
            var run = client.GetDatabase(RunDatabase);
            await run.GetCollection<BsonDocument>("numbers").InsertManyAsync(Enumerable.Range(0, Numbers).Select(i => new BsonDocument { { "_id", i }, { "n", i % 100 } }));
            await run.GetCollection<BsonDocument>("types").InsertOneAsync(new BsonDocument
            {
                { "_id", new ObjectId("65a1b2c3d4e5f60718293a4b") },
                { "double", 8.1 }, { "nan", double.NaN }, { "int", 5 }, { "long", 9_007_199_254_740_993 }, { "decimal", new BsonDecimal128(Decimal128.Parse("1.50")) },
                { "text", "ü" }, { "bool", true }, { "nothing", BsonNull.Value }, { "undefined", BsonUndefined.Value },
                { "date", new BsonDateTime(0) }, { "far", new BsonDateTime(253_402_300_800_001) },
                { "uuid", new BsonBinaryData(new Guid("00112233-4455-6677-8899-aabbccddeeff"), GuidRepresentation.Standard) }, { "bytes", new byte[] { 1, 255 } },
                { "regex", new BsonRegularExpression("^a", "i") }, { "timestamp", new BsonTimestamp(5, 1) }, { "min", BsonMinKey.Value }, { "max", BsonMaxKey.Value },
                { "code", new BsonJavaScript("x => 1") }, { "scoped", new BsonJavaScriptWithScope("x", new BsonDocument("a", 1)) }, { "symbol", BsonSymbol.Create("s") },
                { "document", new BsonDocument("a", new BsonDateTime(0)) }, { "list", new BsonArray { 1, "b" } }
            });
            await run.GetCollection<BsonDocument>("large").InsertOneAsync(new BsonDocument
            {
                { "_id", 1 }, { "text", new string('x', 200_000) }, { "bytes", new byte[100_000] }, { "list", new BsonArray(Enumerable.Range(0, 20_000)) }, { "small", new string('b', 1_000) }
            });
            var wide = client.GetDatabase(WideDatabase);
            for (var i = 0; i < WideCollections; i++)
            {
                await wide.CreateCollectionAsync($"c{i:000}");
            }
        }

        public object ConnectBody(string userName = RootUser, string? password = RootPassword, string? databaseName = null, string? encryption = null,
            string? serverName = null, int? port = null) => new
        {
            serverType = "MongoDB",
            serverName = serverName ?? Host,
            port = port ?? Port,
            userName,
            password,
            databaseName,
            encryption
        };

        // What the server is doing right now for a command on this collection of RunDatabase.
        public async Task<int> RunningAsync(string collection)
        {
            using var client = Client();
            var answer = await client.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("currentOp", 1));
            return answer["inprog"].AsBsonArray.Count(operation => operation["active"].AsBoolean && operation.AsBsonDocument.GetValue("ns", "") == $"{RunDatabase}.{collection}");
        }

        // ApiSession.PostExecuteAsync and RunAsync run in PostgreSQL's database; these are their MongoDB twins.
        public static Task<HttpResponseMessage> PostExecuteAsync(ApiSession session, string connectionId, string text, string executionId, string database = RunDatabase)
            => session.Client.PostAsJsonAsync("/api/databaseCommand", new { connectionId, databaseName = database, cmdQuery = text, executionId });

        // One script by a fresh user. app: null is App.
        public async Task<QueryRun> RunAsync(string text, string database = RunDatabase, AppFixture? app = null, object? body = null)
        {
            var (session, _, _) = await (app ?? App).NewUserAsync();
            using var signedIn = session;
            var connectionId = await ConnectAsync(session, body);
            await using var hub = await session.ListenAsync();
            var executionId = Guid.NewGuid().ToString();
            Assert.Equal(HttpStatusCode.Accepted, (await PostExecuteAsync(session, connectionId, text, executionId, database)).StatusCode);

            var finished = await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(60));
            return new QueryRun(executionId, hub.Statements(executionId), hub.Batches(executionId), finished,
                hub.StatementResults(executionId), hub.Notices(executionId), hub.Arrival(executionId));
        }

        // ApiSession.ConnectAsync connects to PostgreSQL; this is its MongoDB twin. Returns the connection id.
        public async Task<string> ConnectAsync(ApiSession session, object? body = null)
        {
            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", body ?? ConnectBody());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var connectionId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("connectionId").GetString();
            Assert.False(string.IsNullOrEmpty(connectionId));
            return connectionId;
        }
    }
}
