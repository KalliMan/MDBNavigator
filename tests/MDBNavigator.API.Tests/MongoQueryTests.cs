using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.MongoDb;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Reading with commands on MongoDB and FerretDB; mirrors MySqlQueryTests. Written once, run against both servers. The collections come
    // from MongoServerFixture; nobody changes them.
    public abstract class MongoQueryTests
    {
        // Compares each document with every other one, and takes minutes.
        internal const string Slow = "db.numbers.aggregate([{ $lookup: { from: 'numbers', let: { x: '$_id' }, "
            + "pipeline: [{ $match: { $expr: { $eq: [{ $mod: ['$_id', 977] }, { $mod: ['$$x', 971] }] } } }, { $count: 'c' }], as: 'a' } }, { $group: { _id: null, s: { $sum: 1 } } }])";

        private protected readonly MongoServerFixture Fixture;

        protected MongoQueryTests(MongoServerFixture fixture) => Fixture = fixture;

        private protected static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private protected static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        // Each row as JSON, without its absent end.
        private protected static string[] Rows(QueryRun run, int resultSet = 0) => run.Batches
            .Where(batch => batch.GetProperty("resultSetIndex").GetInt32() == resultSet)
            .SelectMany(batch => batch.GetProperty("rows").EnumerateArray()).Select(row => row.GetRawText()).ToArray();

        // The list of columns that holds in the end: "name type".
        private protected static string[] Columns(QueryRun run, int resultSet = 0) => run.Batches
            .Last(batch => batch.GetProperty("resultSetIndex").GetInt32() == resultSet && batch.GetProperty("fields").ValueKind == JsonValueKind.Array)
            .GetProperty("fields").EnumerateArray().Select(field => $"{field.GetProperty("fieldName").GetString()} {field.GetProperty("dataTypeName").GetString()}").ToArray();

        private protected async Task<QueryRun> CompletedAsync(string text, string database = "smoke")
        {
            var run = await Fixture.RunAsync(text, database);
            Assert.True(Status(run) == "Completed", Error(run));
            return run;
        }

        [Fact]
        public async Task A_find_shows_the_documents_with_a_column_for_each_field()
        {
            var run = await CompletedAsync("db.films.find({}, { _id: 0 }).sort({ title: 1 })");

            Assert.Equal(["title string", "year mixed", "rating double", "tags array", "studio document", "note string", "seen date"], Columns(run));
            Assert.Equal([
                """["Alien",1979,8.5,"[\"space\"]","{\"name\": \"Fox\"}"]""",
                """["Brazil","1985",null,null,null,null]""",
                """["Cube",1997,null,null,null,"x","2026-01-02T03:04:05.000Z"]"""], Rows(run));
            Assert.Equal(3, run.Finished.GetProperty("rowCount").GetInt32());
            Assert.Equal(-1, run.Finished.GetProperty("recordsAffected").GetInt32());
        }

        [Fact]
        public async Task Every_type_of_value_arrives()
        {
            var run = await CompletedAsync("db.types.find()", MongoServerFixture.RunDatabase);

            Assert.Equal(["_id objectId", "double double", "nan double", "int int", "long long", "decimal decimal", "text string", "bool bool", "nothing null", "undefined null",
                "date date", "far date", "uuid binData", "bytes binData", "regex regex", "timestamp timestamp", "min minKey", "max maxKey", "code javascript",
                "scoped javascriptWithScope", "symbol symbol", "document document", "list array"], Columns(run));
            var values = Assert.Single(run.Batches).GetProperty("rows")[0].EnumerateArray().Select(value => value.ToString()).ToArray();
            Assert.Equal(["65a1b2c3d4e5f60718293a4b", "8.1", "NaN", "5", "9007199254740993", "1.50", "ü", "True", "", "", "1970-01-01T00:00:00.000Z", "new Date(253402300800001)",
                "00112233-4455-6677-8899-aabbccddeeff", "0x01FF", "/^a/i", "Timestamp(5, 1)", "MinKey()", "MaxKey()", "x => 1", """{"$code": "x", "$scope": {"a": 1}}""", "s",
                """{"a": {"$date": "1970-01-01T00:00:00Z"}}""", """[1, "b"]"""], values);
        }

        // The driver doesn't fetch the second batch for us, and a cursor belongs to its session.
        [Fact]
        public async Task A_long_result_comes_in_batches_and_is_complete()
        {
            var run = await CompletedAsync("db.numbers.find({ _id: { $lt: 1700 } }).sort({ _id: 1 })", MongoServerFixture.RunDatabase);

            Assert.Equal(Enumerable.Range(0, 1700).Select(i => $"[{i},{i % 100}]"), Rows(run));
            Assert.True(run.Batches.Count >= 4);
            Assert.All(run.Batches.SkipLast(1), batch => Assert.False(batch.GetProperty("isLastBatch").GetBoolean()));
            Assert.True(run.Batches[^1].GetProperty("isLastBatch").GetBoolean());
        }

        [Fact]
        public async Task A_field_that_only_later_documents_have_becomes_a_column_when_it_comes()
        {
            var run = await CompletedAsync("db.numbers.aggregate([{ $sort: { _id: 1 } }, { $limit: 600 }, "
                + "{ $project: { late: { $cond: [{ $gte: ['$_id', 550] }, '$_id', '$$REMOVE'] } } }])", MongoServerFixture.RunDatabase);

            Assert.Equal(["_id int", "late int"], Columns(run));
            Assert.Equal(JsonValueKind.Array, run.Batches[1].GetProperty("fields").ValueKind);
            var rows = Rows(run);
            Assert.Equal(("[0]", "[549]", "[550,550]"), (rows[0], rows[549], rows[550]));
        }

        [Fact]
        public async Task The_other_commands_that_read()
        {
            var run = await CompletedAsync("""
                db.films.findOne({ title: 'Cube' }, { title: 1, _id: 0 });
                db.films.aggregate([{ $group: { _id: null, films: { $sum: 1 } } }]);
                db.films.countDocuments({ rating: { $exists: true } });
                db.films.estimatedDocumentCount();
                db.films.find().skip(1).count();
                db.films.distinct('studio.name');
                db.getCollectionNames();
                db.nothing.countDocuments();
                """);

            Assert.Equal(["[\"Cube\"]"], Rows(run, 0));
            Assert.Equal(["[null,3]"], Rows(run, 1));
            Assert.Equal(["[1]"], Rows(run, 2));
            Assert.Equal(["[3]"], Rows(run, 3));
            Assert.Equal(["[2]"], Rows(run, 4));
            Assert.Equal(["[\"Fox\"]"], Rows(run, 5));
            Assert.Equal(["studio.name string"], Columns(run, 5));
            Assert.Equal(["[\"empty\"]", "[\"films\"]", "[\"many\"]"], Rows(run, 6).Where(name => !name.Contains("film_names")).Take(3));
            Assert.Equal(["[0]"], Rows(run, 7));
            Assert.Equal(["count long"], Columns(run, 7));
            Assert.Equal(8, run.StatementResults!.Count);
        }

        [Fact]
        public async Task Indexes_collections_and_the_database_are_documents_too()
        {
            var run = await CompletedAsync("db.films.getIndexes(); db.getCollectionInfos(); db.stats()");

            Assert.Contains("name string", Columns(run, 0));
            Assert.Equal(5, Rows(run, 0).Length);
            Assert.Contains("options document", Columns(run, 1));
            Assert.Contains(Columns(run, 2), column => column.StartsWith("collections "));
            Assert.DoesNotContain(Columns(run, 2), column => column.StartsWith("ok ") || column.StartsWith('$'));
            Assert.Single(Rows(run, 2));
        }

        [Theory]
        [InlineData("db.films.find({ year: 1979 }).explain()")]
        [InlineData("db.films.aggregate([{ $match: { year: 1979 } }]).explain('executionStats')")]
        public async Task A_plan_is_one_document(string text)
        {
            var run = await CompletedAsync(text);

            Assert.Single(Rows(run));
            Assert.NotEmpty(Columns(run));
        }

        [Fact]
        public async Task A_find_that_finds_nothing_has_a_result_without_columns()
        {
            var run = await CompletedAsync("db.films.find({ year: 1 })");

            var batch = Assert.Single(run.Batches);
            Assert.Equal((0, 0), (batch.GetProperty("fields").GetArrayLength(), batch.GetProperty("rows").GetArrayLength()));
            Assert.Equal(1, Assert.Single(run.StatementResults!).GetProperty("resultSetCount").GetInt32());
        }

        [Fact]
        public async Task A_mistake_in_the_last_statement_means_that_nothing_ran()
        {
            var run = await Fixture.RunAsync("db.films.find();\ndb.films.fnd()", "smoke");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Statement 2 of 2 (line 2): ", Error(run));
            Assert.Equal("db.films.find();\ndb.films.".Length, run.Finished.GetProperty("errorOffset").GetInt32());
            Assert.Empty(run.Batches);
            Assert.Empty(run.StatementResults!);
        }

        [Fact]
        public async Task An_error_of_the_server_ends_the_run_and_keeps_what_came_before()
        {
            var run = await Fixture.RunAsync("db.films.countDocuments(); db.films.find({ year: { $nope: 1 } }); db.films.find()", "smoke");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Statement 2 of 3 (line 1): ", Error(run));
            Assert.Contains("$nope", Error(run));
            Assert.Single(run.Batches);
            Assert.Equal(JsonValueKind.Null, run.Finished.GetProperty("errorOffset").ValueKind);
        }

        [Fact]
        public async Task The_users_own_time_limit_ends_a_command_with_its_own_message()
        {
            var run = await Fixture.RunAsync(Slow.Insert(Slow.Length - 1, ", { maxTimeMS: 500 }"));

            Assert.Equal(("Failed", "Stopped after 500 ms, the maxTimeMS of this command."), (Status(run), Error(run)));
        }

        // The first 700 documents come at once, each later one takes long. MongoDB counts on from the first call by itself; FerretDB has to be
        // told with every call.
        [Fact]
        public async Task A_time_limit_also_ends_a_later_batch()
        {
            const string LaterIsSlow = "db.numbers.aggregate([{ $project: { v: { $reduce: { input: { $range: [0, { $cond: [{ $lt: ['$_id', 700] }, 1, 200000] }] }, "
                + "initialValue: 0, in: { $mod: [{ $add: ['$$value', '$$this'] }, 97] } } } } }], { maxTimeMS: 3000 })";
            var clock = Stopwatch.StartNew();

            var run = await Fixture.RunAsync(LaterIsSlow);

            Assert.Equal(("Failed", "Stopped after 3,000 ms, the maxTimeMS of this command."), (Status(run), Error(run)));
            Assert.Equal(500, Rows(run).Length);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"Took {clock.Elapsed}.");
        }

        // How a test stops a run: after the server has begun to work on it.
        private protected async Task<(JsonElement Finished, TimeSpan Took)> StopSlowAsync(AppFixture app)
        {
            var (session, _, _) = await app.NewUserAsync();
            using var signedIn = session;
            var connectionId = await Fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var executionId = Guid.NewGuid().ToString();
            await MongoServerFixture.PostExecuteAsync(session, connectionId, Slow, executionId).ShouldBeAsync(HttpStatusCode.Accepted);
            await UntilRunningAsync(expected: true, TimeSpan.FromSeconds(20));

            var clock = Stopwatch.StartNew();
            await session.Client.PostAsync($"/api/databaseCommand/cancel/{executionId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);
            return (await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(30)), clock.Elapsed);
        }

        private protected async Task UntilRunningAsync(bool expected, TimeSpan timeout)
        {
            var clock = Stopwatch.StartNew();
            while (await Fixture.RunningAsync("numbers") > 0 != expected)
            {
                Assert.True(clock.Elapsed < timeout, expected ? "The command never began." : "The server still works on the command.");
                await Task.Delay(100);
            }
        }

        // ---- The run limits a public demo sets, scaled down in LimitsAppFixture ----

        [Fact]
        public async Task A_result_stops_at_the_row_limit_and_the_script_goes_on()
        {
            var run = await Fixture.RunAsync("db.numbers.find(); db.types.countDocuments()", app: Fixture.Limits);

            Assert.True(Status(run) == "Completed", Error(run));
            Assert.Equal(LimitsAppFixture.MaxRowsPerResultSet, Rows(run).Length);
            Assert.True(run.Batches.Last(batch => batch.GetProperty("resultSetIndex").GetInt32() == 0).GetProperty("truncated").GetBoolean());
            Assert.True(run.Finished.GetProperty("truncated").GetBoolean());
            Assert.Equal(["[1]"], Rows(run, 1));
        }

        [Fact]
        public async Task A_result_of_exactly_the_row_limit_is_complete()
        {
            var run = await Fixture.RunAsync($"db.numbers.find().limit({LimitsAppFixture.MaxRowsPerResultSet})", app: Fixture.Limits);

            Assert.Equal(LimitsAppFixture.MaxRowsPerResultSet, Rows(run).Length);
            Assert.False(run.Finished.GetProperty("truncated").GetBoolean());
        }

        [Fact]
        public async Task A_run_stops_at_its_row_limit()
        {
            var run = await Fixture.RunAsync("db.numbers.aggregate([]); db.numbers.distinct('_id', { _id: { $lt: 50 } }); db.types.find()", app: Fixture.Limits);

            Assert.Equal("Failed", Status(run));
            Assert.Contains("Stopped after more than 100 rows in total", Error(run));
            Assert.Equal(2, run.Statements.Count);
        }

        [Fact]
        public async Task Large_values_are_cut_and_small_ones_never()
        {
            var run = await Fixture.RunAsync("db.large.find()", app: Fixture.Limits);

            var row = Assert.Single(run.Batches).GetProperty("rows")[0];
            Assert.Equal(new string('x', 1000) + "… [cut: 196 KB in total]", row[1].GetString());
            Assert.Equal("[too large to show: 98 KB]", row[2].GetString());
            Assert.StartsWith("[0, 1, 2, 3, ", row[3].GetString());
            Assert.EndsWith("KB in total]", row[3].GetString());
            Assert.Equal(new string('b', 1000), row[4].GetString());
        }

        [Fact]
        public async Task A_run_ends_at_its_time_limit_and_the_server_stops_too()
        {
            var run = await Fixture.RunAsync(Slow, app: Fixture.Limits);

            Assert.Equal(("Failed", "Stopped after 3 seconds, this server's time limit for one run."), (Status(run), Error(run)));
            await UntilRunningAsync(expected: false, TimeSpan.FromSeconds(10));
        }

        // Without a time that goes with the command FerretDB would work on for minutes.
        [Fact]
        public async Task Stop_ends_the_run_at_once_and_the_servers_work_by_the_run_limit()
        {
            var (finished, took) = await StopSlowAsync(Fixture.Limits);

            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            Assert.True(took < TimeSpan.FromSeconds(3), $"Took {took}.");
            await UntilRunningAsync(expected: false, TimeSpan.FromSeconds(10));
        }
    }

    [Collection(MongoCollection.Name)]
    public sealed class MongoQueryTestsOnMongoDb : MongoQueryTests
    {
        public MongoQueryTestsOnMongoDb(MongoAppFixture fixture) : base(fixture)
        {
        }

        // FerretDB doesn't notice that its client has gone.
        [Fact]
        public async Task Stop_ends_the_servers_work_without_any_limit()
        {
            var (finished, _) = await StopSlowAsync(Fixture.App);

            Assert.Equal("Cancelled", finished.GetProperty("status").GetString());
            await UntilRunningAsync(expected: false, TimeSpan.FromSeconds(5));
        }

        // FerretDB has no views.
        [Fact]
        public async Task A_view_is_read_like_a_collection()
        {
            var run = await CompletedAsync($"db.{MongoAppFixture.View}.find({{}}, {{ _id: 0 }}).sort({{ title: 1 }}); db.{MongoAppFixture.View}.estimatedDocumentCount()");

            Assert.Equal(["[\"Cube\"]"], Rows(run));
            Assert.Equal(["[1]"], Rows(run, 1));
        }

        // FerretDB drops a collation (the test on FerretDB).
        [Fact]
        public async Task A_collation_is_used()
        {
            var run = await CompletedAsync("db.films.find({ title: 'ALIEN' }).collation({ locale: 'en', strength: 2 }).count()");

            Assert.Equal(["[1]"], Rows(run));
            Assert.Empty(run.Notices!);
        }

        // FerretDB has no roles.
        [Fact]
        public async Task A_missing_right_is_said_without_the_command()
        {
            var run = await Fixture.RunAsync("db.many.find({ secret: 1 })", "smoke", body: Fixture.ConnectBody(MongoAppFixture.OneUser, MongoAppFixture.UserPassword));

            Assert.Equal(("Failed", "not authorized on smoke to execute command find (Unauthorized)."), (Status(run), Error(run)));
        }

        // The names the hints and the editor's colours go by (MongoOperators). Each is asked for without what it needs: the server complains
        // about that, and not about the name. FerretDB doesn't know them all.
        [Fact]
        public async Task The_server_knows_every_operator_of_the_lists()
        {
            using var client = Fixture.Client();
            var database = client.GetDatabase("smoke");
            string Aggregate(string name, string stage) => $"{{ aggregate: 'films', cursor: {{}}, pipeline: [{stage.Replace("NAME", name)}] }}";
            var commands = MongoOperators.Stages.Where(name => name != "$out").Select(name => (name, Aggregate(name, "{ NAME: {} }")))
                .Concat(MongoOperators.FieldConditions.Select(name => (name, $"{{ find: 'films', filter: {{ a: {{ {name}: 1 }} }} }}")))
                .Concat(MongoOperators.FilterConditions.Select(name => (name, $"{{ find: 'films', filter: {{ {name}: 1 }} }}")))
                .Concat(MongoOperators.Updates.Select(name => (name, $"{{ explain: {{ update: 'films', updates: [{{ q: {{ _id: -1 }}, u: {{ {name}: {{ a: 1 }} }} }}] }} }}")))
                .Concat(MongoOperators.Accumulators.Select(name => (name, Aggregate(name, "{ $group: { _id: null, a: { NAME: 1 } } }"))))
                .Concat(MongoOperators.WindowFunctions.Select(name => (name, Aggregate(name, "{ $setWindowFields: { sortBy: { a: 1 }, output: { a: { NAME: 1 } } } }"))))
                .Concat(MongoOperators.Expressions.Select(name => (name, Aggregate(name, "{ $match: { _id: -1 } }, { $project: { a: { NAME: 1 } } }"))));

            foreach (var (name, command) in commands)
            {
                var error = await Record.ExceptionAsync(() => database.RunCommandAsync<BsonDocument>(BsonDocument.Parse(command)));
                Assert.DoesNotMatch($"(?i)(unknown|unrecognized) .*{System.Text.RegularExpressions.Regex.Escape(name)}", error?.Message ?? "");
            }
            var unknown = await Record.ExceptionAsync(() => database.RunCommandAsync<BsonDocument>(BsonDocument.Parse(Aggregate("$nope", "{ NAME: {} }"))));
            Assert.Matches("(?i)unrecognized .*nope", unknown!.Message);
        }

        // FerretDB's PostgreSQL stores no such text.
        [Fact]
        public async Task A_text_that_is_no_UTF8_does_not_hide_the_result()
            => Assert.Equal("a" + (char)0xFFFD + "b", (await CompletedAsync("db.odd_text.find()", MongoServerFixture.RunDatabase)).Batches[0].GetProperty("rows")[0][1].GetString());
    }

    [Collection(FerretDbCollection.Name)]
    public sealed class MongoQueryTestsOnFerretDb : MongoQueryTests
    {
        public MongoQueryTestsOnFerretDb(FerretDbAppFixture fixture) : base(fixture)
        {
        }

        // It finds "Alien" on MongoDB. When this fails after an update of FerretDB, the warning can go.
        [Fact]
        public async Task A_collation_is_dropped_and_the_user_is_told()
        {
            var run = await CompletedAsync("db.films.find({ title: 'ALIEN' }).collation({ locale: 'en', strength: 2 }).count()");

            Assert.Equal(["[0]"], Rows(run));
            var notice = Assert.Single(run.Notices!);
            Assert.Equal(("WARNING", "FerretDB doesn't use a collation: it compares and sorts texts by their bytes."),
                (notice.GetProperty("severity").GetString(), notice.GetProperty("message").GetString()));
        }
    }
}
