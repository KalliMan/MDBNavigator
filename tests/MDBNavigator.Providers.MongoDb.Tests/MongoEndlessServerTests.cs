using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using System.Buffers.Binary;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // A server that sends more than the app wants to keep: lists without an end, documents and names of any size. What the app reads as a
    // whole has a limit of its own, whatever the server says.
    [Collection(FakeServerCollection.Name)]
    public class MongoEndlessServerTests
    {
        private const int Megabyte = 1024 * 1024;

        private static readonly string LongName = new('n', 5_000);
        private static readonly string CutName = new string('n', 1_000) + "…";

        // Answers as this test wants only after the connect, which asks for the databases too.
        private static async Task<IDatabaseClient> ConnectAsync(FakeMongoServer server)
        {
            var client = await MongoServerTesting.ConnectAsync(server, "shop");
            server.Commands.Clear();
            return client;
        }

        private static async Task<string> ErrorOf(Func<Task> work) => (await Assert.ThrowsAsync<MongoDatabaseException>(() => work().WaitAsync(MongoServerTesting.Limit))).Message;

        private static async Task<long> RunAsync(IDatabaseClient client, string script, Action<QueryBatch>? look = null)
        {
            long rows = 0;
            await foreach (var item in client.Queries.StreamQuery(script, 500))
            {
                if (item is QueryBatch batch)
                {
                    rows += batch.Rows.Count;
                    look?.Invoke(batch);
                }
            }
            return rows;
        }

        [Fact]
        public async Task A_list_without_an_end_is_an_error_and_not_a_part_of_a_list()
        {
            var names = Enumerable.Range(0, 20_000).Select(i => new BsonDocument("name", $"c{i}")).ToList();
            await using var server = new FakeMongoServer { Answer = command => FakeMongoServer.Cursor(command, 7, names) };
            await using var client = await ConnectAsync(server);

            Assert.Equal("The server's list is too long for this app, which reads at most 100,000 entries or 16 MB.", await ErrorOf(() => client.Schema.GetTables()));
            // The sixth answer is one too many, and the server hears that nobody wants the rest.
            Assert.Equal(["listCollections", "getMore", "getMore", "getMore", "getMore", "getMore", "killCursors"], server.Commands);
            Assert.Equal(MongoCursor.TooLong, await ErrorOf(() => RunAsync(client, "db.getCollectionNames()")));
        }

        [Fact]
        public async Task A_list_of_a_few_huge_entries_is_too_long_too()
        {
            var huge = Enumerable.Repeat(new BsonDocument("name", new string('x', Megabyte)), 16).ToList();
            await using var server = new FakeMongoServer
            {
                Answer = command => command.Contains("listDatabases") ? FakeMongoServer.Ok(new BsonElement("databases", new BsonArray(huge))) : FakeMongoServer.Cursor(command, 0, huge)
            };
            // The connect asks for the same list and only looks whether it is allowed.
            await using var client = await ConnectAsync(server);

            Assert.Equal(MongoCursor.TooLong, await ErrorOf(() => client.Schema.GetDatabases()));
            Assert.Equal(MongoCursor.TooLong, await ErrorOf(() => client.Schema.GetTables()));
            Assert.Equal(MongoCursor.TooLong, await ErrorOf(() => client.Schema.GetViews()));
        }

        [Fact]
        public async Task An_answer_that_should_be_short_and_is_not_is_not_read()
        {
            await using var server = new FakeMongoServer { BuildInfo = () => FakeMongoServer.Ok(new("version", "8.0.4"), new("more", new string('x', Megabyte))) };

            Assert.Equal("The server's answer is much larger than it should be, so the app didn't read it.", await ErrorOf(() => MongoServerTesting.ConnectAsync(server)));
            Assert.Equal(0, MongoServerTesting.ClientsInUse());
        }

        [Fact]
        public async Task Answers_without_documents_and_without_an_end_are_not_asked_for_for_ever()
        {
            await using var server = new FakeMongoServer { Answer = command => FakeMongoServer.Cursor(command, 7, []) };
            await using var client = await ConnectAsync(server);

            Assert.Equal("The server goes on answering without a document and without an end, so the app stopped asking.", await ErrorOf(() => client.Schema.GetTables()));
            Assert.Equal(MongoCursor.MaxEmptyAnswers, server.Commands.Count(name => name == "getMore"));
            Assert.Equal(MongoCursor.NothingComes, await ErrorOf(() => RunAsync(client, "db.films.find()")));
        }

        // Only answers in a row count: a search that finds little may bring many empty ones.
        [Fact]
        public async Task Empty_answers_between_others_do_no_harm()
        {
            var calls = 0;
            await using var server = new FakeMongoServer
            {
                Answer = command => ++calls switch
                {
                    2_500 => FakeMongoServer.Cursor(command, 0, []),
                    _ => FakeMongoServer.Cursor(command, 7, calls % 900 == 0 ? [new BsonDocument("a", calls)] : [])
                }
            };
            await using var client = await ConnectAsync(server);
            calls = 0;

            Assert.Equal(2, await RunAsync(client, "db.films.find()").WaitAsync(MongoServerTesting.Limit));
        }

        // Seven bytes each in the answer, and more than a hundred for each one the app would keep: 350 MB. The limit leaves room for the tests
        // that run beside this one.
        [Fact]
        public async Task Millions_of_empty_documents_in_one_answer_are_not_kept()
        {
            const int count = 2_000_000;
            await using var server = new FakeMongoServer { Answer = command => command.Contains("find") ? EmptyDocuments(count) : FakeMongoServer.Ok() };
            await using var client = await ConnectAsync(server);
            long before = 0;
            long most = 0;
            var batches = 0;

            var rows = await RunAsync(client, "db.films.find()", _ =>
            {
                if (batches++ % 1_000 == 0)
                {
                    var used = GC.GetTotalMemory(forceFullCollection: true);
                    before = before == 0 ? used : before;
                    most = Math.Max(most, used - before);
                }
            }).WaitAsync(MongoServerTesting.Limit);

            Assert.Equal(count, rows);
            Assert.True(most < 100 * Megabyte, $"{most / Megabyte} MB");
        }

        // { cursor: { ns: "shop.films", id: 0, firstBatch: [{}, {}, …] }, ok: 1 }, by hand: as objects it would take the test a gigabyte.
        private static byte[] EmptyDocuments(int count)
        {
            // Type, an empty name, and the five bytes of {}.
            ReadOnlySpan<byte> entry = [3, 0, 5, 0, 0, 0, 0];
            var list = new byte[4 + count * entry.Length + 1];
            BinaryPrimitives.WriteInt32LittleEndian(list, list.Length);
            for (var i = 0; i < count; i++)
            {
                entry.CopyTo(list.AsSpan(4 + i * entry.Length));
            }
            var cursor = Document([2, .. "ns\0"u8, 11, 0, 0, 0, .. "shop.films\0"u8, 18, .. "id\0"u8, 0, 0, 0, 0, 0, 0, 0, 0, 4, .. "firstBatch\0"u8, .. list]);
            return Document([3, .. "cursor\0"u8, .. cursor, 16, .. "ok\0"u8, 1, 0, 0, 0]);
        }

        private static byte[] Document(byte[] elements)
        {
            var document = new byte[4 + elements.Length + 1];
            BinaryPrimitives.WriteInt32LittleEndian(document, document.Length);
            elements.CopyTo(document, 4);
            return document;
        }

        // The sample's documents as the projection makes them.
        private static BsonDocument Fields(string name, string type = "string") => new("f", new BsonArray { new BsonDocument { { "k", name }, { "t", type } } });

        private static FakeMongoServer ServerWithSample(IEnumerable<BsonDocument> sample) => new()
        {
            Answer = command => FakeMongoServer.Cursor(command, 0, command.GetElement(0).Name switch
            {
                "find" => sample,
                "listCollections" => [new BsonDocument("name", "films")],
                _ => []
            })
        };

        // The number of documents goes to the browser with the fields, so a smaller sample isn't a secret.
        [Fact]
        public async Task A_sample_has_no_more_documents_than_asked_for_and_no_more_bytes_than_there_is_room_for()
        {
            await using var generous = ServerWithSample(Enumerable.Repeat(Fields("a"), 250));
            await using var large = ServerWithSample(Enumerable.Repeat(Fields(new string('x', 3 * Megabyte)), 5));
            await using var one = await ConnectAsync(generous);
            await using var other = await ConnectAsync(large);

            var definition = await one.Schema.GetTableDefinition("shop", "films").WaitAsync(MongoServerTesting.Limit);
            Assert.Equal((100, 100), (definition.SampleSize, Assert.Single(definition.Columns).SampleCount));
            definition = await other.Schema.GetTableDefinition("shop", "films").WaitAsync(MongoServerTesting.Limit);
            Assert.Equal((2, 2), (definition.SampleSize, Assert.Single(definition.Columns).SampleCount));
        }

        [Fact]
        public async Task A_first_document_that_is_too_large_does_not_look_like_an_empty_collection()
        {
            await using var server = ServerWithSample([Fields(new string('x', 9 * Megabyte))]);
            await using var client = await ConnectAsync(server);

            Assert.Equal("The first document of this collection has more fields than this app can read.", await ErrorOf(() => client.Schema.GetTableDefinition("shop", "films")));
        }

        [Fact]
        public async Task Long_names_are_cut_with_a_mark()
        {
            await using var server = new FakeMongoServer
            {
                Answer = command => command.GetElement(0).Name switch
                {
                    "listDatabases" => FakeMongoServer.Ok(new BsonElement("databases", new BsonArray { new BsonDocument("name", LongName) })),
                    "listIndexes" => FakeMongoServer.Cursor(command, 0, [new BsonDocument { { "name", LongName }, { "key", new BsonDocument(LongName, 1) } }]),
                    "find" => FakeMongoServer.Cursor(command, 0, [Fields(LongName, LongName)]),
                    _ when command.GetValue("filter", new BsonDocument()).AsBsonDocument.Contains("type")
                        => FakeMongoServer.Cursor(command, 0, [new BsonDocument { { "name", LongName }, { "type", "view" }, { "options", new BsonDocument("viewOn", LongName) } }]),
                    _ => FakeMongoServer.Cursor(command, 0, [new BsonDocument("name", LongName)])
                }
            };
            await using var client = await ConnectAsync(server);

            Assert.Equal(CutName, Assert.Single(await client.Schema.GetDatabases().WaitAsync(MongoServerTesting.Limit)).Name);
            Assert.Equal(CutName, Assert.Single(await client.Schema.GetTables().WaitAsync(MongoServerTesting.Limit)).Name);
            var view = Assert.Single(await client.Schema.GetViews().WaitAsync(MongoServerTesting.Limit));
            Assert.Equal((CutName, CutName), (view.Name, view.ViewOn));
            var definition = await client.Schema.GetTableDefinition("shop", "films").WaitAsync(MongoServerTesting.Limit);
            var field = Assert.Single(definition.Columns);
            Assert.Equal((CutName, MongoFields.Unknown), (field.ColumnName, field.DataType));
            var index = Assert.Single(definition.Indexes!);
            Assert.Equal((CutName, CutName), (index.IndexName, index.Detail));
            Assert.Equal(1, await RunAsync(client, "db.getCollectionNames()", batch => Assert.Equal(CutName, Assert.Single(batch.Rows)[0])).WaitAsync(MongoServerTesting.Limit));
        }
    }
}
