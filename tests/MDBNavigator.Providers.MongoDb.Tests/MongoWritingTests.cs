using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Driver;
using System.Globalization;
using System.Net;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // What a write sends, and what the user learns when it goes wrong half way: answers that a real server gives only now and then.
    // The ordinary ones are in the API tests, on both servers.
    [Collection(FakeServerCollection.Name)]
    public class MongoWritingTests
    {
        private static readonly MongoServerInfo MongoDb = new(IsFerretDb: false, new Version(8, 0));
        private static readonly MongoServerInfo FerretDb = new(IsFerretDb: true, new Version(2, 7));

        private sealed record Run(List<QueryStreamItem> Items, List<QueryNotice> Notices, QueryStreamStats Stats, Exception? Error)
        {
            public QueryBatch Batch => Assert.Single(Items.OfType<QueryBatch>());
            public string[] Columns => [.. Batch.Columns!.Select(column => column.Name)];
        }

        private static async Task<Run> RunAsync(FakeMongoServer server, string script, MongoServerInfo? info = null, TimeProvider? clock = null, int? commandTimeoutSeconds = null,
            CancellationToken ct = default)
        {
            var settings = MongoClusters.SettingsFor(MongoServerTesting.Settings(server.Port), IPAddress.Loopback, tls: false, new TaskCompletionSource<Exception>());
            using var client = new MongoClient(settings);
            var database = client.GetDatabase("shop");
            var runner = new MongoQueryRunner(database, MongoWriter.For(MongoServerTesting.Settings(server.Port), database), info ?? MongoDb, clock ?? TimeProvider.System);
            var (items, notices, stats) = (new List<QueryStreamItem>(), new List<QueryNotice>(), new QueryStreamStats());
            var error = await Record.ExceptionAsync(() => DrainAsync().WaitAsync(MongoServerTesting.Limit));
            return new(items, notices, stats, error);

            async Task DrainAsync()
            {
                await foreach (var item in runner.StreamQuery(script, 500, commandTimeoutSeconds, stats: stats, onNotice: notices.Add, ct: ct))
                {
                    items.Add(item);
                }
            }
        }

        private static byte[] Answer(string json) => BsonDocument.Parse(json).ToBson();

        private static FakeMongoServer Answering(string json) => new() { Answer = _ => Answer(json) };

        [Fact]
        public async Task An_id_is_made_here_and_told()
        {
            BsonDocument? sent = null;
            await using var server = new FakeMongoServer { Answer = command => { sent = command; return Answer("{ n: 1, ok: 1 }"); } };

            var run = await RunAsync(server, "db.films.insertOne({ title: 'Alien' })");

            Assert.Null(run.Error);
            var document = sent!["documents"][0].AsBsonDocument;
            Assert.Equal(["_id", "title"], document.Names);
            Assert.Equal(["insertedId"], run.Columns);
            Assert.Equal(document["_id"].AsObjectId.ToString(), Assert.Single(run.Batch.Rows)[0]);
            Assert.Equal(1, run.Stats.RecordsAffected);
            Assert.Equal([new ChangedObject("films", ObjectChange.Contents)], run.Stats.ChangedObjects);
        }

        [Fact]
        public async Task An_upserted_document_does_not_count_as_matched()
        {
            await using var server = Answering("{ n: 1, nModified: 0, upserted: [{ index: 0, _id: 7 }], ok: 1 }");

            var run = await RunAsync(server, "db.films.updateOne({ _id: 7 }, { $set: { a: 1 } }, { upsert: true })");

            Assert.Equal(["matchedCount", "modifiedCount", "upsertedId"], run.Columns);
            Assert.Equal([0, 0, 7], Assert.Single(run.Batch.Rows).Select(Convert.ToInt32));
            Assert.Equal(1, run.Items.OfType<StatementFinished>().Single().RecordsAffected);
        }

        // RecordsAffected is an int for every type of server; what the user reads is the row.
        [Theory]
        [InlineData("db.films.deleteMany({})", "{ n: NumberLong('5000000000'), ok: 1 }", new[] { "deletedCount" }, new[] { 5_000_000_000 })]
        [InlineData("db.films.updateMany({}, { $set: { a: 1 } })", "{ n: NumberLong('5000000001'), nModified: NumberLong('5000000000'), ok: 1 }",
            new[] { "matchedCount", "modifiedCount" }, new[] { 5_000_000_001, 5_000_000_000 })]
        public async Task A_count_can_be_larger_than_an_int(string command, string answer, string[] columns, long[] counts)
        {
            await using var server = Answering(answer);

            var run = await RunAsync(server, command);

            Assert.Equal(columns, run.Columns);
            Assert.All(run.Batch.Columns!, column => Assert.Equal("long", column.DataTypeName));
            Assert.Equal(counts, Assert.Single(run.Batch.Rows).Select(value => Convert.ToInt64(value, CultureInfo.InvariantCulture)));
            Assert.Equal(int.MaxValue, run.Stats.RecordsAffected);
        }

        [Fact]
        public async Task A_name_for_an_index_is_made_as_mongosh_makes_it()
        {
            BsonDocument? sent = null;
            await using var server = new FakeMongoServer { Answer = command => { sent = command; return Answer("{ numIndexesBefore: 2, numIndexesAfter: 2, ok: 1 }"); } };

            var run = await RunAsync(server, "db.films.createIndex({ year: -1, title: 1, place: '2dsphere' }, { unique: true })");

            Assert.Equal(BsonDocument.Parse("{ key: { year: -1, title: 1, place: '2dsphere' }, name: 'year_-1_title_1_place_2dsphere', unique: true }"), sent!["indexes"][0]);
            // It was there already.
            Assert.Equal(false, Assert.Single(run.Batch.Rows)[1]);
            Assert.StartsWith("There is an index", Assert.Single(run.Notices).Message);
        }

        // Nothing: what stands in the message about the rest.
        [Theory]
        [InlineData(true, "{ n: 2, writeErrors: [{ index: 2, code: 11000, errmsg: 'dup' }], ok: 1 }", 2, "dup. This is about document 3 of the 4 in the list. The 2 before it were inserted and stay. Those after it were not tried.")]
        [InlineData(true, "{ n: 1, writeErrors: [{ index: 1, code: 11000, errmsg: 'dup' }], ok: 1 }", 1, "dup. This is about document 2 of the 4 in the list. The one before it was inserted and stays. Those after it were not tried.")]
        [InlineData(true, "{ n: 0, writeErrors: [{ index: 0, code: 11000, errmsg: 'dup' }], ok: 1 }", 0, "dup. This is about document 1 of the 4 in the list. Nothing was inserted. Those after it were not tried.")]
        [InlineData(true, "{ n: 3, writeErrors: [{ index: 3, code: 11000, errmsg: 'dup' }], ok: 1 }", 3, "dup. This is about document 4 of the 4 in the list. The 3 before it were inserted and stay.")]
        [InlineData(false, "{ n: 3, writeErrors: [{ index: 1, code: 11000, errmsg: 'dup' }], ok: 1 }", 3, "dup. This is about document 2 of the 4 in the list. The other 3 were inserted and stay.")]
        [InlineData(false, "{ n: 2, writeErrors: [{ index: 1, code: 11000, errmsg: 'dup' }, { index: 2, code: 121, errmsg: 'x' }], ok: 1 }", 2, "dup. This is about document 2 of the 4 in the list. 1 more had errors too. 2 were inserted and stay.")]
        public async Task A_half_done_insertMany_says_what_stays(bool ordered, string answer, int inserted, string message)
        {
            await using var server = Answering(answer);

            var run = await RunAsync(server, $"db.films.insertMany([{{}}, {{}}, {{}}, {{}}], {{ ordered: {(ordered ? "true" : "false")} }})");

            var error = Assert.IsType<MongoDatabaseException>(run.Error);
            Assert.Equal((message, 11000), (error.Message, error.Code));
            Assert.Equal(inserted, run.Stats.RecordsAffected);
            Assert.Empty(run.Items.OfType<StatementFinished>());
        }

        // MongoDB says 0 here, whatever it did; FerretDB has taken everything back.
        [Fact]
        public async Task An_updateMany_with_an_error_may_have_changed_some_documents_in_MongoDB()
        {
            await using var server = Answering("{ n: 0, nModified: 0, writeErrors: [{ index: 0, code: 14, errmsg: 'Cannot increment' }], ok: 1 }");

            Assert.Equal($"Cannot increment. {MongoWriteTexts.PartStays}", (await RunAsync(server, "db.films.updateMany({}, { $inc: { a: 1 } })")).Error!.Message);
            Assert.Equal("Cannot increment", (await RunAsync(server, "db.films.updateOne({}, { $inc: { a: 1 } })")).Error!.Message);
            Assert.Equal("Cannot increment", (await RunAsync(server, "db.films.updateMany({}, { $inc: { a: 1 } })", FerretDb)).Error!.Message);
        }

        // Nothing was changed then, so nobody has to look.
        [Theory]
        [InlineData("db.films.deleteMany({})", 13, "not authorized on shop to execute command delete")]
        [InlineData("db.films.aggregate([{ $merge: 'copy' }])", 13435, "not primary and secondaryOk=false")]
        [InlineData("db.films.aggregate([{ $mach: {} }, { $merge: 'copy' }])", 40324, "Unrecognized pipeline stage name: '$mach'")]
        [InlineData("db.films.updateMany({}, { $sett: { a: 1 } })", 9, "Unknown modifier: $sett. Expected a valid update modifier")]
        public async Task An_error_found_before_the_work_leaves_no_doubt(string command, int code, string message)
        {
            await using var server = new FakeMongoServer { Answer = _ => FakeMongoServer.Error(code, message) };

            Assert.Equal(message, Assert.IsType<MongoDatabaseException>((await RunAsync(server, command)).Error).Message);
        }

        [Fact]
        public async Task A_document_that_breaks_the_rules_of_its_collection_says_which_and_where_it_was()
        {
            await using var server = Answering("{ n: 1, ok: 1, writeErrors: [{ index: 1, code: 121, errmsg: 'Document failed validation', errInfo: { failingDocumentId: 1, details: "
                + "{ operatorName: '$gte', specifiedAs: { year: { $gte: 1900 } }, reason: 'comparison failed', consideredValue: 3 } } }] }");

            var error = (await RunAsync(server, "db.films.insertMany([{ year: 1979 }, { year: 3 }])")).Error!;

            Assert.Equal("Document failed validation. This is about document 2 of the 2 in the list. The one before it was inserted and stays."
                + "\nDETAIL: comparison failed (rule: {\"year\": {\"$gte\": 1900}}, value: 3)\nHINT: " + MongoErrorHints.ValidatorHint, new MongoErrorDescriber().Describe(error));
        }

        // The driver's exception came through instead, with its own words, and what may stay changed wasn't said.
        [Theory]
        [InlineData("db.films.findOneAndUpdate({}, { $set: { a: 1 } })", "Document failed validation")]
        [InlineData("db.films.aggregate([{ $merge: 'copy' }])", "Document failed validation. " + MongoWriteTexts.PartStays)]
        public async Task A_deep_value_in_the_reason_does_not_hide_the_error(string command, string message)
        {
            var answer = new BsonDocument
            {
                { "ok", 0.0 }, { "code", 121 }, { "errmsg", "Document failed validation" }, { "errInfo", new BsonDocument("details", MongoValidationTextTests.TooDeep(120)) }
            }.ToBson(writerSettings: new BsonBinaryWriterSettings { MaxSerializationDepth = 1000 });
            await using var server = new FakeMongoServer { Answer = _ => answer };

            var error = Assert.IsType<MongoDatabaseException>((await RunAsync(server, command)).Error);

            Assert.Equal((message, 121), (error.Message, error.Code));
            Assert.StartsWith("too deep (value: ", error.Detail);
        }

        [Fact]
        public async Task A_change_that_the_replica_set_did_not_confirm_is_an_error_that_says_it_was_made()
        {
            await using var server = Answering("{ n: 1, ok: 1, writeConcernError: { code: 64, codeName: 'WriteConcernFailed', errmsg: 'waiting for replication timed out' } }");

            var run = await RunAsync(server, "db.films.insertOne({ a: 1 })");

            var error = Assert.IsType<MongoDatabaseException>(run.Error);
            Assert.Equal(($"waiting for replication timed out (WriteConcernFailed). {MongoWriteAnswer.NotConfirmed}", 64), (error.Message, error.Code));
            Assert.Equal(1, run.Stats.RecordsAffected);
        }

        [Fact]
        public async Task The_time_limit_of_the_server_leaves_a_part_only_in_MongoDB()
        {
            await using var server = new FakeMongoServer { Answer = _ => FakeMongoServer.Error(50, "operation exceeded time limit") };

            var many = Assert.IsType<ChangesKeptException>((await RunAsync(server, "db.films.updateMany({}, { $inc: { a: 1 } })", commandTimeoutSeconds: 5)).Error);
            Assert.StartsWith("The updateMany had begun, and what it had changed by then stays", many.Message);
            Assert.EndsWith("Look at \"films\" before you run it again.", many.Message);
            Assert.Equal(("Stopped after 5 seconds, this server's time limit for one command.", 50), (many.InnerException!.Message, ((MongoDatabaseException)many.InnerException).Code));

            // One document is changed as a whole or not at all.
            Assert.IsType<MongoDatabaseException>((await RunAsync(server, "db.films.updateOne({}, { $inc: { a: 1 } })", commandTimeoutSeconds: 5)).Error);
            Assert.IsType<MongoDatabaseException>((await RunAsync(server, "db.films.updateMany({}, { $inc: { a: 1 } })", FerretDb, commandTimeoutSeconds: 5)).Error);
            // The user's own limit is no limit of this server.
            Assert.Equal(0, Assert.IsType<MongoDatabaseException>((await RunAsync(server, "db.films.findOneAndDelete({}, { maxTimeMS: 100 })")).Error).Code);
        }

        [Fact]
        public async Task FerretDB_says_inside_its_answer_that_the_time_was_up()
        {
            await using var server = Answering("{ n: 0, nModified: 0, ok: 1, writeErrors: [{ index: 0, code: 67371461, errmsg: 'canceling statement due to statement timeout' }] }");

            var error = Assert.IsType<MongoDatabaseException>((await RunAsync(server, "db.films.updateMany({}, { $inc: { a: 1 } })", FerretDb, commandTimeoutSeconds: 5)).Error);

            Assert.Equal(("Stopped after 5 seconds, this server's time limit for one command.", 50), (error.Message, error.Code));
        }

        [Theory]
        [InlineData("db.films.updateMany({}, { $inc: { a: 1 } })", false, "The updateMany was already sent. What it has changed stays, and that can be nothing, a part or everything")]
        [InlineData("db.films.drop()", false, "The drop was already sent, so it may have been carried out.")]
        [InlineData("db.films.updateMany({}, { $inc: { a: 1 } })", true, "The updateMany was already sent. FerretDB doesn't stop a command, so it may still be carried out.")]
        [InlineData("db.a.insertOne({});\ndb.films.deleteMany({})", false, "Statement 2 of 2 (line 2), deleteMany, was already sent.")]
        public async Task A_stopped_write_says_what_may_stay(string script, bool isFerretDb, string message)
        {
            using var stop = new CancellationTokenSource();
            await using var server = new FakeMongoServer
            {
                Answer = command =>
                {
                    if (command.GetElement(0).Name == "insert")
                    {
                        return Answer("{ n: 1, ok: 1 }");
                    }
                    if (command.GetElement(0).Name == "killSessions")
                    {
                        return FakeMongoServer.Ok();
                    }
                    stop.CancelAfter(TimeSpan.FromMilliseconds(100));
                    return FakeMongoServer.Silence;
                }
            };

            var run = await RunAsync(server, script, isFerretDb ? FerretDb : MongoDb, ct: stop.Token);

            Assert.StartsWith(message, Assert.IsType<ChangesKeptException>(run.Error).Message);
            // The log takes the message of an error that has none behind it (LoggedError), and this one names the collection.
            Assert.IsType<OperationCanceledException>(run.Error.InnerException, exactMatch: false);
            // MongoDB doesn't end a write by itself; FerretDB would only say that it does.
            Assert.Equal(isFerretDb ? 0 : 1, server.Commands.Count(name => name == "killSessions"));
            // The tree looks again although nobody knows what happened; an update without upsert makes no collection.
            Assert.Equal(script.Contains("drop"), run.Stats.ChangedObjects.Contains(new ChangedObject("films", ObjectChange.List)));
        }

        // A write that is over when Stop comes is reported, and the next one isn't sent.
        [Fact]
        public async Task Stop_between_two_writes_is_an_ordinary_stop()
        {
            using var stop = new CancellationTokenSource();
            await using var server = Answering("{ n: 1, ok: 1 }");
            var settings = MongoClusters.SettingsFor(MongoServerTesting.Settings(server.Port), IPAddress.Loopback, tls: false, new TaskCompletionSource<Exception>());
            using var client = new MongoClient(settings);
            var database = client.GetDatabase("shop");
            var runner = new MongoQueryRunner(database, MongoWriter.For(MongoServerTesting.Settings(server.Port), database), MongoDb, TimeProvider.System);
            var finished = 0;

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var item in runner.StreamQuery("db.a.insertOne({}); db.b.insertOne({})", 500, ct: stop.Token))
                {
                    if (item is QueryBatch)
                    {
                        await stop.CancelAsync();
                    }
                    finished += item is StatementFinished { IsAfterStop: true } ? 1 : 0;
                }
            });

            Assert.Equal((1, 1), (finished, server.Commands.Count(name => name == "insert")));
        }

        [Fact]
        public async Task A_server_that_hangs_up_or_says_nothing_leaves_it_open_what_was_done()
        {
            await using var gone = new FakeMongoServer { Answer = _ => FakeMongoServer.HangUp };
            var lost = Assert.IsType<ChangesKeptException>((await RunAsync(gone, "db.films.insertOne({})")).Error);
            Assert.Equal(MongoErrors.ConnectionLost, lost.InnerException!.Message);
            Assert.Contains("the server didn't confirm that it has stopped, so it may still be going on. What it changes stays.", lost.Message);
            // Never sent a second time.
            Assert.Single(gone.Commands, "insert");

            await using var silent = new FakeMongoServer { Answer = _ => FakeMongoServer.Silence };
            var unanswered = Assert.IsType<ChangesKeptException>((await RunAsync(silent, "db.films.insertOne({})", clock: new MongoServerTesting.HastyClock(), commandTimeoutSeconds: 5)).Error);
            Assert.Equal("The server didn't answer within 35 seconds, so the app stopped waiting.", unanswered.InnerException!.Message);

            await using var odd = Answering("{ n: 'many', ok: 1 }");
            Assert.Equal(MongoErrors.Unreadable, Assert.IsType<ChangesKeptException>((await RunAsync(odd, "db.films.insertOne({})")).Error).InnerException!.Message);
        }

        // The server is asked for the plan and never for the work. That it writes nothing then is a fact about MongoDB (MongoWriteTests of
        // the API tests); FerretDB doesn't get it, see below.
        [Theory]
        [InlineData("{ $out: 'x' }", "queryPlanner")]
        [InlineData("{ $out: 'x' }", "executionStats")]
        [InlineData("{ $merge: { into: 'x' } }", "executionStats")]
        [InlineData("{ $merge: { into: 'x' } }", "allPlansExecution")]
        public async Task An_explained_out_or_merge_is_sent_inside_explain(string stage, string verbosity)
        {
            BsonDocument? sent = null;
            await using var server = new FakeMongoServer { Answer = command => { sent = command; return Answer("{ stages: [], ok: 1 }"); } };

            var run = await RunAsync(server, $"db.films.aggregate([{{ $match: {{}} }}, {stage}]).explain('{verbosity}')");

            Assert.Null(run.Error);
            Assert.Equal(["explain"], server.Commands.Where(name => name != "buildInfo"));
            Assert.Equal(("explain", verbosity), (sent!.GetElement(0).Name, sent["verbosity"].AsString));
            Assert.Equal(new BsonArray { BsonDocument.Parse("{ $match: {} }"), BsonDocument.Parse(stage) }, sent["explain"]["pipeline"]);
            // The tree has nothing to look at again.
            Assert.Empty(run.Stats.ChangedObjects);
        }

        [Theory]
        [InlineData("db.createView('v', 'films', [])")]
        [InlineData("db.films.aggregate([{ $out: 'x' }]).explain()")]
        [InlineData("db.films.aggregate([{ $merge: 'x' }]).explain('executionStats')")]
        [InlineData("db.createCollection('x', { collation: { locale: 'en' } })")]
        public async Task What_FerretDB_must_not_get_stops_the_whole_script(string command)
        {
            await using var server = Answering("{ n: 1, ok: 1 }");

            var run = await RunAsync(server, "db.films.insertOne({});\n" + command, FerretDb);

            // A difference of the server's and nobody's fault: not counted against a guest.
            Assert.False(Assert.IsType<MongoScriptException>(run.Error).IsRefusal);
            Assert.DoesNotContain("insert", server.Commands);
        }

        // The longest text there can be, full of what grows most: a command of MongoDB's may have 16 MB.
        [Fact]
        public void No_text_makes_a_command_that_is_too_large_to_send()
        {
            const int Limit = 16 * 1024 * 1024;
            var documents = "db.a.insertMany([" + string.Concat(Enumerable.Repeat("{},", (MongoScriptLimits.MaxScriptLength - 20) / 3)) + "])";
            var numbers = "db.a.insertOne({a:[" + string.Concat(Enumerable.Repeat("1,", (MongoScriptLimits.MaxScriptLength - 25) / 2)) + "]})";

            foreach (var script in new[] { documents, numbers })
            {
                var size = MongoWriteCommand.From(MongoScriptTesting.Command(script), "shop").Command.ToBson().Length;
                Assert.True(size < Limit, $"{size}");
            }
        }
    }
}
