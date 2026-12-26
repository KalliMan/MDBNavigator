using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using System.Net;
using System.Text;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // What the provider makes of a server that isn't what it should be: too old, broken, or out to harm the app. The errors are
    // this app's own words, without the server's address.
    [Collection(FakeServerCollection.Name)]
    public class MongoHostileServerTests
    {
        private static async Task<List<QueryBatch>> RunAsync(IDatabaseClient client, string script, int? maxRows = 1000, int? maxRowBytes = null, int? commandTimeoutSeconds = null)
        {
            var batches = new List<QueryBatch>();
            await foreach (var item in client.Queries.StreamQuery(script, 100, commandTimeoutSeconds, maxRows, maxRowBytes))
            {
                if (item is QueryBatch batch)
                {
                    batches.Add(batch);
                }
            }
            return batches;
        }

        private static async Task<MongoDatabaseException> ErrorOf(Func<Task> work)
        {
            var error = await Assert.ThrowsAsync<MongoDatabaseException>(() => work().WaitAsync(MongoServerTesting.Limit));
            Assert.DoesNotContain("127.0.0.1", error.ToString());
            return error;
        }

        [Fact]
        public async Task A_server_too_old_for_the_driver_is_named_without_its_address()
        {
            await using var server = new FakeMongoServer { Hello = () => FakeMongoServer.HelloOf(2) };

            Assert.Equal("This app can't talk to this server's version. It needs MongoDB 4.4 or later.", (await ErrorOf(() => MongoServerTesting.ConnectAsync(server))).Message);
            Assert.Equal(0, MongoServerTesting.ClientsInUse());
        }

        // Answers as JSON, and what is wrong with each.
        public static TheoryData<string> OddAnswers =>
        [
            // No cursor, or not one.
            "{ ok: 1 }",
            "{ ok: 1, cursor: 'x' }",
            // Parts of other types than they should be.
            "{ ok: 1, cursor: { id: 'x', ns: 'shop.films', firstBatch: [] } }",
            "{ ok: 1, cursor: { id: NumberLong(0), ns: 5, firstBatch: [] } }",
            "{ ok: 1, cursor: { id: NumberLong(0), ns: 'x', firstBatch: [] } }",
            "{ ok: 1, cursor: { id: NumberLong(0), ns: 'shop.films', firstBatch: 7 } }",
            "{ ok: 1, cursor: { id: NumberLong(0), ns: 'shop.films', firstBatch: [1, 2] } }",
            // The driver itself reads these two.
            "{ ok: 1, operationTime: 'x', cursor: { id: NumberLong(0), ns: 'shop.films', firstBatch: [] } }",
            "{ ok: 1, $clusterTime: 5, cursor: { id: NumberLong(0), ns: 'shop.films', firstBatch: [] } }"
        ];

        [Theory]
        [MemberData(nameof(OddAnswers))]
        public async Task An_answer_that_makes_no_sense_is_an_error_in_plain_words(string answer)
        {
            await using var server = new FakeMongoServer { Answer = command => command.Contains("listDatabases") ? FakeMongoServer.Ok() : BsonDocument.Parse(answer).ToBson() };
            await using var client = await MongoServerTesting.ConnectAsync(server, "shop");

            Assert.Equal(MongoErrors.Unreadable, (await ErrorOf(() => client.Schema.GetTables())).Message);
            Assert.Equal(MongoErrors.Unreadable, (await ErrorOf(() => client.Schema.GetViews())).Message);
            Assert.Equal(MongoErrors.Unreadable, (await ErrorOf(() => client.Schema.GetTableDefinition("shop", "films"))).Message);
            // Here the documents are read after the answer.
            Assert.Contains((await ErrorOf(() => RunAsync(client, "db.films.find()"))).Message, new[] { MongoErrors.Unreadable, MongoQueryRunner.Unreadable });
            Assert.Equal(MongoErrors.Unreadable, (await ErrorOf(() => RunAsync(client, "db.getCollectionNames()"))).Message);
            Assert.Equal(MongoErrors.Unreadable, (await ErrorOf(() => RunAsync(client, "db.films.countDocuments()"))).Message);
            Assert.Equal(MongoErrors.Unreadable, (await ErrorOf(() => RunAsync(client, "db.films.estimatedDocumentCount()"))).Message);
            Assert.Contains((await ErrorOf(() => RunAsync(client, "db.films.distinct('a')"))).Message, new[] { MongoErrors.Unreadable, MongoQueryRunner.Unreadable });
        }

        [Fact]
        public async Task A_list_of_databases_that_makes_no_sense_is_an_error_in_plain_words()
        {
            var isConnected = false;
            await using var server = new FakeMongoServer { Answer = _ => isConnected ? BsonDocument.Parse("{ ok: 1, databases: [{ name: 5 }] }").ToBson() : FakeMongoServer.Ok() };
            await using var client = await MongoServerTesting.ConnectAsync(server);
            isConnected = true;

            Assert.Equal(MongoErrors.Unreadable, (await ErrorOf(() => client.Schema.GetDatabases())).Message);
        }

        // Bytes that aren't a document at all: a length that isn't true, a type nobody knows.
        [Theory]
        [InlineData(new byte[] { 200, 0, 0, 0, 0 })]
        [InlineData(new byte[] { 12, 0, 0, 0, 99, 97, 0, 1, 2, 3, 4, 0 })]
        [InlineData(new byte[] { 255, 255, 255, 255, 0 })]
        public async Task Broken_bytes_are_an_error_in_plain_words(byte[] answer)
        {
            var isConnected = false;
            await using var server = new FakeMongoServer { Answer = _ => isConnected ? answer : FakeMongoServer.Ok() };
            await using var client = await MongoServerTesting.ConnectAsync(server, "shop");
            isConnected = true;

            Assert.Equal(MongoErrors.Unreadable, (await ErrorOf(() => client.Schema.GetTables())).Message);
            Assert.Equal(MongoErrors.Unreadable, (await ErrorOf(() => RunAsync(client, "db.films.find()"))).Message);
        }

        [Fact]
        public async Task A_server_that_hangs_up_is_a_lost_connection()
        {
            var isConnected = false;
            await using var server = new FakeMongoServer { Answer = _ => isConnected ? FakeMongoServer.HangUp : FakeMongoServer.Ok() };
            await using var client = await MongoServerTesting.ConnectAsync(server, "shop");
            isConnected = true;

            Assert.Equal(MongoErrors.ConnectionLost, (await ErrorOf(() => client.Schema.GetTables())).Message);
        }

        // A list of names must not go missing because one name has bytes that aren't UTF-8.
        [Fact]
        public async Task A_name_with_broken_characters_does_not_hide_the_others()
        {
            var isConnected = false;
            await using var server = new FakeMongoServer
            {
                Answer = command =>
                {
                    if (!isConnected)
                    {
                        return FakeMongoServer.Ok();
                    }
                    var answer = FakeMongoServer.Cursor(command, 0, [new BsonDocument("name", "films"), new BsonDocument("name", "caf~")]);
                    answer[answer.AsSpan().IndexOf("caf~"u8) + 3] = 0xE9;
                    return answer;
                }
            };
            await using var client = await MongoServerTesting.ConnectAsync(server, "shop");
            isConnected = true;

            Assert.Equal(["caf" + (char)0xFFFD, "films"], (await client.Schema.GetTables().WaitAsync(MongoServerTesting.Limit)).Select(table => table.Name));
        }

        // The sign-in's first answer has to repeat what the driver sent. This one doesn't, as a server wouldn't that only pretends.
        [Fact]
        public async Task A_server_that_signs_in_wrongly_is_not_trusted()
        {
            await using var server = new FakeMongoServer
            {
                Answer = _ => new BsonDocument { { "conversationId", 1 }, { "done", false }, { "payload", Encoding.UTF8.GetBytes("r=somebodyelse,s=c2FsdHNhbHRzYWx0c2FsdA==,i=4096") }, { "ok", 1.0 } }.ToBson()
            };

            var error = await ErrorOf(() => new MongoProvider().ConnectAsync(MongoServerTesting.Settings(server.Port, userName: "ann"), [IPAddress.Loopback]));

            Assert.Equal("The sign-in failed: the server's part of it was wrong. It may not be the server you expect.", error.Message);
        }

        // No server is at fault here: the driver refuses the password itself, once it knows that the sign-in is SCRAM-SHA-256.
        [Fact]
        public async Task A_password_with_a_forbidden_character_is_said_to_be_the_reason()
        {
            await using var server = new FakeMongoServer
            {
                Hello = () => new BsonDocument(BsonSerializer.Deserialize<BsonDocument>(FakeMongoServer.HelloOf(25)).Append(new BsonElement("saslSupportedMechs", new BsonArray { "SCRAM-SHA-256" }))).ToBson(),
                Answer = command =>
                {
                    var nonce = Encoding.UTF8.GetString(command["payload"].AsByteArray).Split("r=")[1];
                    return new BsonDocument { { "conversationId", 1 }, { "done", false }, { "payload", Encoding.UTF8.GetBytes($"r={nonce}x,s=c2FsdHNhbHRzYWx0c2FsdA==,i=4096") }, { "ok", 1.0 } }.ToBson();
                }
            };
            var settings = MongoServerTesting.Settings(server.Port, userName: "ann") with { Password = "sec" + (char)7 + "ret" };

            var error = await ErrorOf(() => new MongoProvider().ConnectAsync(settings, [IPAddress.Loopback]));

            Assert.Equal(MongoClusters.PasswordNotAllowed, error.Message);
        }

        // The connect dialog shows a message and nothing under it.
        [Fact]
        public async Task A_replica_set_that_is_not_set_up_says_so_at_the_sign_in()
        {
            await using var server = new FakeMongoServer { Answer = _ => FakeMongoServer.Error(13436, "node is not in primary or recovering state") };

            var error = await ErrorOf(() => new MongoProvider().ConnectAsync(MongoServerTesting.Settings(server.Port), [IPAddress.Loopback]));

            Assert.Equal($"node is not in primary or recovering state. {MongoErrorHints.NoReplicaSetYet}", error.Message);
            // Also where the describer answers: a request that has to open the connection anew. The hint stands there once.
            Assert.Equal(error.Message, new MongoErrorDescriber().Describe(error));
        }
    }
}
