using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // MySQL's and MariaDB's table copy through the API and the hub; mirrors SqlServerTableCopyApiTests. What is copied, and how exactly,
    // is in MySqlTableCopyTests. Each fact makes its own database and drops it.
    public abstract class MySqlTableCopyApiTests : IAsyncLifetime
    {
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);
        // The provider waits 10 seconds for the server to end a stopped copy.
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

        private readonly MySqlServerFixture _fixture;
        private readonly MySqlCopyServer _server;
        private readonly string _database = $"copy_api_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _connectionId = "";

        protected MySqlTableCopyApiTests(MySqlServerFixture fixture)
        {
            _fixture = fixture;
            _server = new MySqlCopyServer(fixture.Host, fixture.Port, fixture.IsMariaDb);
        }

        public async Task InitializeAsync()
        {
            await _server.ExecAsync("", $"CREATE DATABASE {_database}");
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _connectionId = await _fixture.ConnectAsync(_session);
            _hub = await _session.ListenAsync();
            // The copy's messages come at once; make sure the hub has joined the tab's group first.
            await MySqlServerFixture.RunAsync(_session, _connectionId, "SELECT 1", _hub, _database);
        }

        public async Task DisposeAsync()
        {
            await _server.ExecAsync("", $"DROP DATABASE {_database}");
            await _hub.DisposeAsync();
            _session.Dispose();
        }

        private Task<HttpResponseMessage> PostCopyAsync(string copyId, string sourceTable, string targetTable, string mode = "Create", string? targetConnectionId = null,
            string? targetDatabase = null, string? targetSchema = null, string? sourceSchema = null)
            => _session.Client.PostAsJsonAsync("/api/tableCopy", new
            {
                copyId,
                sourceConnectionId = _connectionId,
                sourceDatabase = _database,
                sourceSchema = sourceSchema ?? _database,
                sourceTable,
                targetConnectionId = targetConnectionId ?? _connectionId,
                targetDatabase = targetDatabase ?? _database,
                targetSchema = targetSchema ?? targetDatabase ?? _database,
                targetTable,
                mode
            });

        private async Task<JsonElement> FinishedAsync(string copyId, Task<HttpResponseMessage> post)
        {
            await post.ShouldBeAsync(HttpStatusCode.Accepted);
            return await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);
        }

        private Task<JsonElement> CopyAsync(string sourceTable, string targetTable, string mode = "Create", string? targetConnectionId = null, string? targetDatabase = null, string? targetSchema = null,
            string? sourceSchema = null)
        {
            var copyId = Guid.NewGuid().ToString();
            return FinishedAsync(copyId, PostCopyAsync(copyId, sourceTable, targetTable, mode, targetConnectionId, targetDatabase, targetSchema, sourceSchema));
        }

        private static string? Text(JsonElement finished, string property) => finished.GetProperty(property).GetString();

        private Task<string> TablesAsync() => _server.TextAsync("", $"SELECT COALESCE(GROUP_CONCAT(TABLE_NAME ORDER BY TABLE_NAME), '') FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{_database}'");

        [Fact]
        public async Task A_copy_reports_progress_and_finishes_with_its_notes()
        {
            await _server.ExecAsync(_database, "CREATE TABLE t (id int PRIMARY KEY, v varchar(10), KEY i (v)); INSERT INTO t VALUES (1, '漢'), (2, NULL); ANALYZE TABLE t");
            var copyId = Guid.NewGuid().ToString();

            var finished = await FinishedAsync(copyId, PostCopyAsync(copyId, "t", "t2"));

            Assert.True(Text(finished, "status") == "Completed", $"Copy failed: {Text(finished, "error")}");
            Assert.Equal(2, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Equal(JsonValueKind.Null, finished.GetProperty("errorCode").ValueKind);
            Assert.Equal("The new table doesn't have these of the source's: indexes `i`.", finished.GetProperty("notes").EnumerateArray().Single().GetString());
            Assert.Equal(await _server.ContentAsync(_database, "t"), await _server.ContentAsync(_database, "t2"));
            var progress = _hub.CopyProgress(copyId);
            Assert.Equal(0, progress[0].GetProperty("rowsCopied").GetInt64());
            Assert.Equal("TableCopyFinished", _hub.CopyArrival(copyId)[^1]);
        }

        [Fact]
        public async Task The_name_limit_is_64_characters()
        {
            Assert.Contains("at most 64 characters", await (await PostCopyAsync(Guid.NewGuid().ToString(), "t", new string('x', 65)).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
            Assert.Equal("Table missing was not found.", Text(await CopyAsync("missing", new string('x', 64)), "error"));
        }

        [Fact]
        public async Task What_makes_no_sense_is_refused()
        {
            await _server.ExecAsync(_database, "CREATE TABLE t (id int); INSERT INTO t VALUES (1)");
            var postgres = await _session.ConnectAsync();
            var toPostgres = await CopyAsync("t", "t", targetConnectionId: postgres, targetDatabase: AppFixture.Database, targetSchema: "public");
            Assert.Equal("Failed", Text(toPostgres, "status"));
            Assert.Equal("Copying a table from MySQL to PostgreSQL is not supported yet.", Text(toPostgres, "error"));

            const string schema = "For MySQL and MariaDB the schema is the database: the two must be the same.";
            Assert.Equal(schema, Text(await CopyAsync("t", "u", targetSchema: "other"), "error"));
            Assert.Equal(schema, Text(await CopyAsync("t", "u", sourceSchema: "other"), "error"));
            // Another connection to the same server, which the request can't tell.
            var second = await _fixture.ConnectAsync(_session);
            Assert.Equal("A table can't be copied into itself.", Text(await CopyAsync("t", "t", "Append", second), "error"));
            Assert.Equal("t", await TablesAsync());
        }

        // PostgreSQL can be read, so this is found out only when the table is open there.
        [Fact]
        public async Task From_PostgreSQL_only_the_writing_half_is_missing()
        {
            var postgres = await _session.ConnectAsync();
            var copyId = Guid.NewGuid().ToString();
            var body = new Dictionary<string, object?>
            {
                ["sourceConnectionId"] = postgres, ["sourceDatabase"] = AppFixture.Database, ["sourceSchema"] = "public", ["sourceTable"] = "smoke_items",
                ["targetConnectionId"] = _connectionId, ["targetDatabase"] = _database, ["targetSchema"] = _database, ["targetTable"] = "t",
                ["mode"] = "Create"
            };
            const string message = "Copying a table from PostgreSQL to MySQL is not supported yet.";

            var review = await _session.Client.PostAsJsonAsync("/api/tableCopy/review", body).ShouldBeAsync(HttpStatusCode.BadRequest);
            body["copyId"] = copyId;
            var finished = await FinishedAsync(copyId, _session.Client.PostAsJsonAsync("/api/tableCopy", body));

            Assert.Equal(message, await review.ErrorMessageAsync());
            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal(message, Text(finished, "error"));
            Assert.Equal("", await TablesAsync());
        }

        // The message may quote a value, which the user sees and the log doesn't get.
        [Fact]
        public async Task A_refused_row_is_told_without_its_value_in_the_log()
        {
            await _server.ExecAsync(_database, "CREATE TABLE t (v varchar(30)); INSERT INTO t VALUES ('secret-value-210k'); CREATE TABLE w (v varchar(30) CHARACTER SET ascii PRIMARY KEY); INSERT INTO w VALUES ('secret-value-210k')");
            var finished = await CopyAsync("t", "w", "Append");
            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Contains("Duplicate entry 'secret-value-210k'", Text(finished, "error"));
            Assert.NotEmpty(_fixture.App.Factory.Log.With("Table copy"));
            Assert.Empty(_fixture.App.Factory.Log.With("secret-value-210k"));
        }

        [Fact]
        public async Task When_something_stayed_the_message_does_not_say_that_nothing_was_written()
        {
            await _server.ExecAsync(_database, "CREATE TABLE t (id int); INSERT INTO t VALUES (1), (1); CREATE TABLE u (id int PRIMARY KEY); CREATE TABLE isam (id int) ENGINE = MyISAM;"
                + " CREATE TRIGGER tr AFTER INSERT ON u FOR EACH ROW INSERT INTO isam VALUES (NEW.id)");
            var finished = await CopyAsync("t", "u", "Append");
            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal("OutcomeUnknown", Text(finished, "errorCode"));
            Assert.EndsWith("No rows were added to u, but a trigger also wrote to a table that can't roll back, and what it wrote there stays.", Text(finished, "error"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Stop_or_a_disconnect_cancels_a_running_copy_and_leaves_no_table(bool disconnect)
        {
            await _server.ExecAsync(_database, "CREATE TABLE n (id int PRIMARY KEY); INSERT INTO n WITH RECURSIVE r AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM r WHERE i < 1000) SELECT i FROM r;"
                + " CREATE TABLE big (id int PRIMARY KEY, pad varchar(2000) CHARACTER SET latin1); INSERT INTO big SELECT a.id * 1000 + b.id, REPEAT('x', 2000) FROM n a JOIN n b ON b.id <= 100");
            var target = await _fixture.ConnectAsync(_session);
            var copyId = Guid.NewGuid().ToString();
            await PostCopyAsync(copyId, "big", "big2", targetConnectionId: target).ShouldBeAsync(HttpStatusCode.Accepted);
            await _hub.WaitForCopyProgressAsync(copyId, p => p.GetProperty("rowsCopied").GetInt64() > 0, TimeSpan.FromSeconds(15));

            await (disconnect ? _session.Client.PostAsync($"/api/databaseConnection/disconnect/{target}", null).ShouldBeAsync(HttpStatusCode.OK)
                : _session.Client.PostAsync($"/api/tableCopy/cancel/{copyId}", null).ShouldBeAsync(HttpStatusCode.NoContent));

            Assert.Equal("Cancelled", Text(await _hub.WaitForCopyFinishedAsync(copyId, StopTimeout), "status"));
            Assert.Equal("big,n", await TablesAsync());
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlTableCopyApiTestsOnMySql : MySqlTableCopyApiTests
    {
        public MySqlTableCopyApiTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlTableCopyApiTestsOnMariaDb : MySqlTableCopyApiTests
    {
        public MySqlTableCopyApiTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
