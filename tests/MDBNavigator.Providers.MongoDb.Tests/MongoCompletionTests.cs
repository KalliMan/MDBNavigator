using MDBNavigator.Providers.Abstractions.Schema;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Diagnostics;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // The names for autocomplete and the assistant, from a server that has any number of them. A real one is in the API tests.
    [Collection(FakeServerCollection.Name)]
    public class MongoCompletionTests
    {
        private static FakeMongoServer Server(IEnumerable<string> collections, Func<BsonDocument, byte[]> find, string type = "collection") => new()
        {
            Answer = command => command.GetElement(0).Name switch
            {
                "listCollections" => FakeMongoServer.Cursor(command, 0, collections.Select(name => new BsonDocument { { "name", name }, { "type", type } })),
                "find" => find(command),
                _ => FakeMongoServer.Ok()
            }
        };

        private static byte[] Films(BsonDocument command) => FakeMongoServer.Cursor(command, 0, [MongoFieldPathsTests.Answer("{ _id: 1, address: { city: 'x' } }")]);

        private static async Task<CompletionSchema> ReadAsync(FakeMongoServer server)
        {
            await using var client = await MongoServerTesting.ConnectAsync(server, "shop");
            return await client.Schema.GetCompletionSchema().WaitAsync(MongoServerTesting.Limit);
        }

        [Fact]
        public async Task Each_collection_has_its_fields_and_how_a_command_writes_them()
        {
            await using var server = Server(["films", "my-films", "system.views", "a\nb", "stats"], Films);

            var schema = await ReadAsync(server);

            Assert.Equal(["shop"], schema.SearchPath);
            Assert.Equal(["shop"], schema.Schemas);
            Assert.False(schema.Truncated);
            Assert.True(schema.CaseSensitive);
            Assert.Equal([("films", "db.films"), ("my-films", "db.getCollection(\"my-films\")"), ("stats", "db.getCollection(\"stats\")")], schema.Relations.Select(relation => (relation.Name, relation.Written)));
            Assert.All(schema.Relations, relation => Assert.Equal(("shop", "table", false), (relation.Schema, relation.Kind, relation.ColumnsUnknown)));
            Assert.Equal([("_id", "int"), ("address", "document"), ("address.city", "string")], schema.Relations[0].Columns.Select(field => (field.Name, field.DataType)));
        }

        [Fact]
        public async Task The_newest_documents_of_a_collection_are_asked_for_and_a_view_as_it_comes()
        {
            var asked = new List<BsonDocument>();
            byte[] Find(BsonDocument command)
            {
                lock (asked)
                {
                    asked.Add(command);
                }
                return Films(command);
            }
            await using (var server = Server(["films"], Find))
            {
                await ReadAsync(server);
            }
            await using (var server = Server(["new_films"], Find, "view"))
            {
                Assert.Equal("view", Assert.Single((await ReadAsync(server)).Relations).Kind);
            }

            Assert.Equal(-1, asked[0]["sort"]["$natural"].AsInt32);
            Assert.False(asked[1].Contains("sort"));
            Assert.All(asked, command => Assert.Equal((100, 1000), (command["limit"].ToInt32(), command["maxTimeMS"].ToInt32())));
        }

        // It would read and sort all of it.
        [Fact]
        public async Task FerretDB_is_asked_for_the_first_documents()
        {
            BsonDocument? asked = null;
            await using var server = Server(["films"], command => Films(asked = command));
            using var client = new MongoClient(new MongoClientSettings { Server = new MongoServerAddress("127.0.0.1", server.Port), DirectConnection = true });

            await new MongoSchemaReader(client, "shop", null, isFerretDb: true, new MongoSampling(), TimeProvider.System).GetCompletionSchema().WaitAsync(MongoServerTesting.Limit);

            Assert.False(asked!.Contains("sort"));
        }

        [Fact]
        public async Task A_name_that_can_be_a_value_is_not_for_the_assistant()
        {
            await using var server = Server(["people"], command => FakeMongoServer.Cursor(command, 0, [MongoFieldPathsTests.Answer("{ name: 'x', '+1 555 0100': 5 }")]));

            Assert.Equal([("name", false), ("+1 555 0100", true)], Assert.Single((await ReadAsync(server)).Relations).Columns.Select(field => (field.Name, field.NotForAssistant)));
        }

        // Its rights, a view that fails, bytes that are no answer: the others still have theirs.
        [Fact]
        public async Task A_collection_that_can_not_be_read_is_there_without_fields()
        {
            await using var server = Server(["films", "odd", "secret"], command => command["find"].AsString switch
            {
                "secret" => FakeMongoServer.Error(13, "not authorized on shop to execute command { find: 1 }"),
                "odd" => FakeMongoServer.Cursor(command, 0, [new BsonDocument("f", 5)]),
                _ => Films(command)
            });

            var schema = await ReadAsync(server);

            Assert.Equal([("films", false, 3), ("odd", true, 0), ("secret", true, 0)], schema.Relations.Select(relation => (relation.Name, relation.ColumnsUnknown, relation.Columns.Count)));
        }

        [Fact]
        public async Task Without_a_connection_there_is_no_list()
        {
            await using var server = Server(["films"], _ => FakeMongoServer.HangUp);

            Assert.Equal(MongoErrors.ConnectionLost, (await Assert.ThrowsAsync<MongoDatabaseException>(() => ReadAsync(server))).Message);
        }

        [Fact]
        public async Task A_server_that_says_nothing_costs_seconds_and_the_names_are_there()
        {
            await using var server = Server(["films"], _ => FakeMongoServer.Silence);
            var clock = Stopwatch.StartNew();

            var schema = await ReadAsync(server);

            Assert.True(Assert.Single(schema.Relations).ColumnsUnknown);
            Assert.False(schema.ColumnsMissingForNow);
            Assert.InRange(clock.Elapsed, MongoCompletion.SampleTime * 0.9, TimeSpan.FromSeconds(20));
        }

        // One command for each, so not of any number.
        [Fact]
        public async Task Only_the_first_collections_are_asked_for_their_fields()
        {
            await using var server = Server(Enumerable.Range(0, 10_500).Select(i => $"c{i:00000}"), Films);

            var schema = await ReadAsync(server);

            Assert.True(schema.Truncated);
            Assert.Equal(MongoCompletion.MaxCollections, schema.Relations.Count);
            Assert.Equal(MongoCompletion.MaxSampled, server.Commands.Count(name => name == "find"));
            Assert.Equal(MongoCompletion.MaxSampled, schema.Relations.Count(relation => !relation.ColumnsUnknown));
            Assert.All(schema.Relations.Take(MongoCompletion.MaxSampled), relation => Assert.False(relation.ColumnsUnknown));
        }

        // 200 collections with 500 fields of 200 characters each would be 20 MB for the browser.
        [Fact]
        public async Task All_names_together_have_a_limit()
        {
            var fields = MongoFieldPathsTests.Answer(new BsonDocument(Enumerable.Range(0, 500).Select(i => new BsonElement($"{new string('x', 190)}{i:000}", 1))));
            await using var server = Server(Enumerable.Range(0, 100).Select(i => $"c{i:000}"), command => FakeMongoServer.Cursor(command, 0, [fields]));

            var schema = await ReadAsync(server);

            Assert.True(schema.Truncated);
            Assert.Equal(100, schema.Relations.Count);
            Assert.InRange(schema.Relations.SelectMany(relation => relation.Columns).Sum(field => field.Name.Length), MongoCompletion.MaxText / 2, MongoCompletion.MaxText);
        }

        // Also those of the collections alone.
        [Fact]
        public async Task So_have_long_names_of_collections()
        {
            await using var server = Server(Enumerable.Range(0, 9_000).Select(i => $"{new string('c', 200)}{i:0000}"), Films);

            var schema = await ReadAsync(server);

            Assert.True(schema.Truncated);
            Assert.InRange(schema.Relations.Sum(relation => relation.Name.Length + relation.Written!.Length), MongoCompletion.MaxText / 2, MongoCompletion.MaxText);
        }

        // An answer of 16 MB for each of 200 collections.
        [Fact]
        public async Task The_answers_are_not_kept_whatever_their_size()
        {
            var huge = new BsonDocument("f", new BsonArray { new BsonDocument { { "k", new string('x', 3_000_000) }, { "t", "int" } } });
            await using var server = Server(["films"], command => FakeMongoServer.Cursor(command, 0, [huge]));

            Assert.True(Assert.Single((await ReadAsync(server)).Relations).ColumnsUnknown);
        }

        [Fact]
        public async Task After_enough_bytes_no_more_is_asked()
        {
            // Just under the limit of one.
            var large = new BsonDocument("f", new BsonArray { new BsonDocument { { "k", new string('x', 2_000_000) }, { "t", "int" } } });
            await using var server = Server(Enumerable.Range(0, 60).Select(i => $"c{i}"), command => FakeMongoServer.Cursor(command, 0, [large]));

            Assert.True((await ReadAsync(server)).Truncated);

            // 16 MB, and what was on its way already.
            Assert.InRange(server.Commands.Count(name => name == "find"), 8, 13);
        }

        [Fact]
        public async Task Stop_ends_it()
        {
            await using var server = Server(["films"], _ => FakeMongoServer.Silence);
            await using var client = await MongoServerTesting.ConnectAsync(server, "shop");
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Schema.GetCompletionSchema(stop.Token).WaitAsync(TimeSpan.FromSeconds(4)));
        }
    }
}
