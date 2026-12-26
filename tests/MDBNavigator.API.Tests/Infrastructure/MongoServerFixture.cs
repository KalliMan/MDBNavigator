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
        public const string RootUser = "root";
        public const string RootPassword = "Smoke-root-1";
        public const string OddName = "Mixed Case \"q\"/ü";

        public AppFixture App { get; } = new();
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
            await Task.WhenAll(server, App.InitializeAsync());
            (Host, Port) = await server;
            using var client = Client();
            await SeedAsync(client);
            await SeedOwnAsync(client);
        }

        public async Task DisposeAsync()
        {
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
            // One after another: the tree reads the newest first.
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
