using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // SQL Server's table copy through the API and the hub: what TableCopyTests shows for PostgreSQL. What is copied, and how
    // exactly, is in SqlServerTableCopyTests. Each fact makes its own database and drops it.
    [Collection(SqlServerCollection.Name)]
    public sealed class SqlServerTableCopyApiTests : IAsyncLifetime
    {
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);
        // The provider waits 3 seconds for SqlClient to react to a stop.
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

        private readonly SqlServerAppFixture _fixture;
        private readonly string _database = $"copy_api_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _connectionId = "";

        public SqlServerTableCopyApiTests(SqlServerAppFixture fixture) => _fixture = fixture;

        public async Task InitializeAsync()
        {
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _connectionId = await _fixture.ConnectAsync(_session);
            _hub = await _session.ListenAsync();
            // The copy's messages come at once; make sure the hub has joined the tab's group first.
            await SqlServerAppFixture.EnsureListeningAsync(_session, _connectionId, _hub);
            await RunAsync($"CREATE DATABASE {_database}", SqlServerAppFixture.Database);
        }

        public async Task DisposeAsync()
        {
            await RunAsync($"SET DEADLOCK_PRIORITY HIGH; ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {_database};", SqlServerAppFixture.Database);
            await _hub.DisposeAsync();
            _session.Dispose();
        }

        // ---- Helpers ----

        private async Task<QueryRun> RunAsync(string sql, string? database = null)
        {
            var run = await SqlServerAppFixture.RunAsync(_session, _connectionId, sql, _hub, database ?? _database);
            Assert.True(run.Finished.GetProperty("status").GetString() == "Completed", $"Setup failed: {run.Finished.GetProperty("error")}");
            return run;
        }

        private async Task<string> ScalarAsync(string sql) => (await RunAsync(sql)).Batches[0].GetProperty("rows")[0][0].ToString();

        private Task<HttpResponseMessage> PostCopyAsync(string copyId, string sourceTable, string targetTable, string mode = "Create", string? targetConnectionId = null,
            string? sourceConnectionId = null, string? sourceDatabase = null, string sourceSchema = "dbo", string? targetDatabase = null, string targetSchema = "dbo")
            => _session.Client.PostAsJsonAsync("/api/tableCopy", new
            {
                copyId,
                sourceConnectionId = sourceConnectionId ?? _connectionId,
                sourceDatabase = sourceDatabase ?? _database,
                sourceSchema,
                sourceTable,
                targetConnectionId = targetConnectionId ?? _connectionId,
                targetDatabase = targetDatabase ?? _database,
                targetSchema,
                targetTable,
                mode
            });

        private async Task<JsonElement> FinishedAsync(string copyId, Task<HttpResponseMessage> post)
        {
            await post.ShouldBeAsync(HttpStatusCode.Accepted);
            return await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);
        }

        private static string? Text(JsonElement finished, string property) => finished.GetProperty(property).GetString();

        private const string BigTable = "CREATE TABLE dbo.big (id int NOT NULL PRIMARY KEY, pad char(1000) NOT NULL); INSERT dbo.big SELECT value, 'x' FROM GENERATE_SERIES(1, 300000);";

        // ---- Tests ----

        [Fact]
        public async Task A_copy_reports_progress_and_finishes_with_its_notes()
        {
            await RunAsync("CREATE TABLE dbo.t (id int PRIMARY KEY, v nvarchar(10), r rowversion); INSERT dbo.t (id, v) VALUES (1, N'漢'), (2, NULL);");
            var copyId = Guid.NewGuid().ToString();

            var finished = await FinishedAsync(copyId, PostCopyAsync(copyId, "t", "t2"));

            Assert.True(Text(finished, "status") == "Completed", $"Copy failed: {Text(finished, "error")}");
            Assert.Equal(2, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Equal(JsonValueKind.Null, finished.GetProperty("errorCode").ValueKind);
            Assert.Equal("SQL Server gives the rowversion column [r] new values.", finished.GetProperty("notes")[0].GetString());
            Assert.StartsWith("The source database doesn't allow snapshot isolation", finished.GetProperty("notes")[1].GetString());
            Assert.Equal("1=漢;2=", await ScalarAsync("SELECT STRING_AGG(CONCAT(id, '=', v), ';') WITHIN GROUP (ORDER BY id) FROM dbo.t2"));
            var progress = _hub.CopyProgress(copyId);
            Assert.Equal(0, progress[0].GetProperty("rowsCopied").GetInt64());
            Assert.Equal(2, progress[0].GetProperty("estimatedRows").GetInt64());
            Assert.Equal("TableCopyFinished", _hub.CopyArrival(copyId)[^1]);
            Assert.Equal(1, _hub.CopyArrival(copyId).Count(name => name == "TableCopyFinished"));

            // Written differently, but the same table.
            copyId = Guid.NewGuid().ToString();
            finished = await FinishedAsync(copyId, PostCopyAsync(copyId, "t", "T", mode: "Append"));
            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal("A table can't be copied into itself.", Text(finished, "error"));
            Assert.Equal("2", await ScalarAsync("SELECT COUNT(*) FROM dbo.t"));
        }

        [Fact]
        public async Task The_name_limit_is_the_target_servers()
        {
            var postgres = await _session.ConnectAsync();
            Task<HttpResponseMessage> PostAsync(int length, string target) => PostCopyAsync(Guid.NewGuid().ToString(), "missing", new string('x', length), targetConnectionId: target);

            var copyId = Guid.NewGuid().ToString();
            var finished = await FinishedAsync(copyId, PostCopyAsync(copyId, "missing", new string('x', 128)));
            Assert.Equal("Table dbo.missing was not found.", Text(finished, "error"));
            Assert.Contains("at most 128 characters", await (await PostAsync(129, _connectionId).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
            Assert.Contains("at most 63 characters", await (await PostAsync(64, postgres).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());

            // A connection that is gone is the copy's outcome, not a bad request.
            copyId = Guid.NewGuid().ToString();
            finished = await FinishedAsync(copyId, PostCopyAsync(copyId, "missing", new string('x', 128), targetConnectionId: Guid.NewGuid().ToString()));
            Assert.Equal("NotConnected", Text(finished, "errorCode"));
        }

        [Fact]
        public async Task Between_two_server_types_a_copy_is_refused()
        {
            var postgres = await _session.ConnectAsync();
            await RunAsync("CREATE TABLE dbo.t (id int);");

            var copyId = Guid.NewGuid().ToString();
            var toPostgres = await FinishedAsync(copyId, PostCopyAsync(copyId, "t", "t", targetConnectionId: postgres, targetDatabase: AppFixture.Database, targetSchema: "public"));
            copyId = Guid.NewGuid().ToString();
            var fromPostgres = await FinishedAsync(copyId, PostCopyAsync(copyId, "smoke_items", "t2", sourceConnectionId: postgres, sourceDatabase: AppFixture.Database, sourceSchema: "public"));

            foreach (var finished in new[] { toPostgres, fromPostgres })
            {
                Assert.Equal("Failed", Text(finished, "status"));
                Assert.Equal("Copying between different database types is not supported yet.", Text(finished, "error"));
            }
            Assert.Equal("1", await ScalarAsync("SELECT COUNT(*) FROM sys.tables"));
        }

        [Fact]
        public async Task When_rows_stayed_the_message_does_not_say_that_nothing_was_written()
        {
            await RunAsync("CREATE TABLE dbo.t (id int); INSERT dbo.t VALUES (1); CREATE TABLE dbo.u (id int);");
            await RunAsync("CREATE TRIGGER dbo.tr ON dbo.u AFTER INSERT AS WHILE @@TRANCOUNT > 0 COMMIT;");
            var copyId = Guid.NewGuid().ToString();

            var finished = await FinishedAsync(copyId, PostCopyAsync(copyId, "t", "u", mode: "Append"));

            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal("OutcomeUnknown", Text(finished, "errorCode"));
            Assert.Equal("A trigger of dbo.u saved the rows before the copy was checked. Look at dbo.u before you go on.", Text(finished, "error"));
            Assert.Equal("1", await ScalarAsync("SELECT COUNT(*) FROM dbo.u"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Stop_or_a_disconnect_cancels_a_running_copy_and_leaves_no_table(bool disconnect)
        {
            await RunAsync(BigTable);
            var target = await _fixture.ConnectAsync(_session);
            var copyId = Guid.NewGuid().ToString();
            await PostCopyAsync(copyId, "big", "big2", targetConnectionId: target).ShouldBeAsync(HttpStatusCode.Accepted);
            var moving = await _hub.WaitForCopyProgressAsync(copyId, p => p.GetProperty("rowsCopied").GetInt64() > 0, TimeSpan.FromSeconds(15));
            Assert.Equal(300000, moving!.Value.GetProperty("estimatedRows").GetInt64());

            await (disconnect ? _session.Client.PostAsync($"/api/databaseConnection/disconnect/{target}", null).ShouldBeAsync(HttpStatusCode.OK)
                : _session.Client.PostAsync($"/api/tableCopy/cancel/{copyId}", null).ShouldBeAsync(HttpStatusCode.NoContent));

            Assert.Equal("Cancelled", Text(await _hub.WaitForCopyFinishedAsync(copyId, StopTimeout), "status"));
            Assert.Equal("big", await ScalarAsync("SELECT STRING_AGG(name, ',') FROM sys.tables"));
        }
    }
}
