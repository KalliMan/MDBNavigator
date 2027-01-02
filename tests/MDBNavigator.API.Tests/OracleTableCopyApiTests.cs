using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Oracle's table copy through the API and the hub, of one table and of several; mirrors MySqlTableCopyApiTests and MySqlTableCopyBatchExistingTests. What is copied,
    // and how exactly, is in OracleTableCopyTests. Each test makes its own two schemas and drops them.
    public abstract class OracleTableCopyApiTests : IAsyncLifetime
    {
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);
        // The provider waits 5 seconds for the server to end a stopped copy, and removes the new table.
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

        private readonly OracleServerFixture _fixture;
        private OracleTestSchema _source = null!;
        private OracleTestSchema _target = null!;
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _sourceId = "";
        private string _targetId = "";

        protected OracleTableCopyApiTests(OracleServerFixture fixture) => _fixture = fixture;

        public async Task InitializeAsync()
        {
            _source = await OracleTestSchema.CreateAsync(_fixture);
            _target = await OracleTestSchema.CreateAsync(_fixture);
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _sourceId = await ConnectAsync(_source);
            _targetId = await ConnectAsync(_target);
            _hub = await _session.ListenAsync();
            // The copy's messages come at once; make sure the hub has joined the tab's group first.
            var executionId = Guid.NewGuid().ToString();
            await _session.Client.PostAsJsonAsync("/api/databaseCommand", new { connectionId = _sourceId, databaseName = _source.User, cmdQuery = "SELECT 1 FROM dual", executionId }).ShouldBeAsync(HttpStatusCode.Accepted);
            await _hub.WaitForFinishedAsync(executionId, CopyTimeout);
        }

        public async Task DisposeAsync()
        {
            await _hub.DisposeAsync();
            _session.Dispose();
            await _source.DisposeAsync();
            await _target.DisposeAsync();
        }

        private Task<string> ConnectAsync(OracleTestSchema schema) => _fixture.ConnectAsync(_session, _fixture.ConnectBody(schema.User, OracleTestSchema.Password));

        private Task<HttpResponseMessage> PostCopyAsync(string copyId, string sourceTable, string targetTable, string mode = "Create", string? targetId = null)
            => _session.Client.PostAsJsonAsync("/api/tableCopy", new
            {
                copyId,
                sourceConnectionId = _sourceId, sourceDatabase = _source.User, sourceSchema = _source.User, sourceTable,
                targetConnectionId = targetId ?? _targetId, targetDatabase = _target.User, targetSchema = _target.User, targetTable,
                mode
            });

        private async Task<JsonElement> CopyAsync(string sourceTable, string targetTable, string mode = "Create")
        {
            var copyId = Guid.NewGuid().ToString();
            await PostCopyAsync(copyId, sourceTable, targetTable, mode).ShouldBeAsync(HttpStatusCode.Accepted);
            return await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);
        }

        private static string? Text(JsonElement finished, string property) => finished.GetProperty(property).GetString();

        private Task<string> TablesAsync() => _target.LineAsync("SELECT table_name FROM user_tables ORDER BY 1");

        // ---- One table ----

        [Fact]
        public async Task A_copy_reports_progress_and_finishes_with_its_notes()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER PRIMARY KEY, v VARCHAR2(10))", "CREATE INDEX i ON t (v)", "INSERT INTO t VALUES (1, 'ü')", "INSERT INTO t VALUES (2, NULL)");
            var copyId = Guid.NewGuid().ToString();
            await PostCopyAsync(copyId, "T", "T2").ShouldBeAsync(HttpStatusCode.Accepted);

            var finished = await _hub.WaitForCopyFinishedAsync(copyId, CopyTimeout);

            Assert.True(Text(finished, "status") == "Completed", $"Copy failed: {Text(finished, "error")}");
            Assert.Equal(2, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Equal(JsonValueKind.Null, finished.GetProperty("errorCode").ValueKind);
            Assert.Equal("The new table doesn't have these of the source's: indexes I.", finished.GetProperty("notes").EnumerateArray().Single().GetString());
            Assert.Equal(await _source.DumpAsync("T"), await _target.DumpAsync("T2"));
            Assert.Equal(0, _hub.CopyProgress(copyId)[0].GetProperty("rowsCopied").GetInt64());
            Assert.Equal("TableCopyFinished", _hub.CopyArrival(copyId)[^1]);
        }

        [Fact]
        public async Task The_name_limit_is_128()
        {
            Assert.Contains("at most 128 characters", await (await PostCopyAsync(Guid.NewGuid().ToString(), "T", new string('X', 129)).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
            Assert.Equal($"Table {_source.User}.MISSING was not found.", Text(await CopyAsync("MISSING", new string('X', 128)), "error"));
        }

        // The message may quote a value (23 does for a broken key), which the user sees and the log doesn't get.
        [Fact]
        public async Task A_refused_row_is_told_without_its_value_in_the_log()
        {
            await _source.ExecAsync("CREATE TABLE t (v VARCHAR2(30))", "INSERT INTO t VALUES ('secret-value-221k')");
            await _target.ExecAsync("CREATE TABLE w (v VARCHAR2(30) PRIMARY KEY)", "INSERT INTO w VALUES ('secret-value-221k')");

            var finished = await CopyAsync("T", "W", "Append");

            Assert.Equal("Failed", Text(finished, "status"));
            Assert.StartsWith("Row 1 of the source: ORA-00001: ", Text(finished, "error"));
            Assert.NotEmpty(_fixture.App.Factory.Log.With("Table copy"));
            Assert.Empty(_fixture.App.Factory.Log.With("secret-value-221k"));
        }

        [Fact]
        public async Task When_something_stayed_the_message_does_not_say_that_nothing_was_written()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)", "INSERT INTO t VALUES (1)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER PRIMARY KEY)", "CREATE TABLE seen (id NUMBER)",
                "CREATE TRIGGER audit_u BEFORE INSERT ON u FOR EACH ROW DECLARE PRAGMA AUTONOMOUS_TRANSACTION; BEGIN INSERT INTO seen VALUES (:NEW.id); COMMIT; END;");

            var finished = await CopyAsync("T", "U", "Append");

            Assert.Equal("Failed", Text(finished, "status"));
            Assert.Equal("OutcomeUnknown", Text(finished, "errorCode"));
            Assert.EndsWith("(AUDIT_U), and what that wrote stays.", Text(finished, "error"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Stop_or_a_disconnect_cancels_a_running_copy_and_leaves_no_table(bool disconnect)
        {
            await _source.ExecAsync("CREATE TABLE big NOLOGGING AS SELECT level AS id, RPAD('x', 2000, 'x') AS pad FROM dual CONNECT BY level <= 30000");
            var target = await ConnectAsync(_target);
            var copyId = Guid.NewGuid().ToString();
            await PostCopyAsync(copyId, "BIG", "BIG2", targetId: target).ShouldBeAsync(HttpStatusCode.Accepted);
            await _hub.WaitForCopyProgressAsync(copyId, p => p.GetProperty("rowsCopied").GetInt64() > 0, TimeSpan.FromSeconds(20));

            await (disconnect ? _session.Client.PostAsync($"/api/databaseConnection/disconnect/{target}", null).ShouldBeAsync(HttpStatusCode.OK)
                : _session.Client.PostAsync($"/api/tableCopy/cancel/{copyId}", null).ShouldBeAsync(HttpStatusCode.NoContent));

            Assert.Equal("Cancelled", Text(await _hub.WaitForCopyFinishedAsync(copyId, StopTimeout), "status"));
            Assert.Equal("", await TablesAsync());
        }

        // ---- Several tables ----

        private Dictionary<string, object?> Batch(string mode, params string[] tables) => new()
        {
            ["copyId"] = Guid.NewGuid().ToString(),
            ["sourceConnectionId"] = _sourceId, ["sourceDatabase"] = _source.User, ["sourceSchema"] = _source.User,
            ["targetConnectionId"] = _targetId, ["targetDatabase"] = _target.User, ["targetSchema"] = _target.User,
            ["tables"] = tables, ["mode"] = mode
        };

        private async Task MakeFamiliesAsync()
        {
            foreach (var schema in new[] { _source, _target })
            {
                await schema.ExecAsync("CREATE TABLE parent (id NUMBER PRIMARY KEY)", "CREATE TABLE child (id NUMBER PRIMARY KEY, up NUMBER REFERENCES parent (id))");
            }
            await _source.ExecAsync("INSERT INTO parent VALUES (1)", "INSERT INTO parent VALUES (2)", "INSERT INTO child VALUES (1, 2)");
            await _target.ExecAsync("INSERT INTO parent VALUES (9)", "INSERT INTO child VALUES (9, 9)");
        }

        private async Task<string> FamilyAsync() => $"{await _target.LineAsync("SELECT id FROM parent ORDER BY id")} {await _target.LineAsync("SELECT id FROM child ORDER BY id")}";

        [Fact]
        public async Task Several_new_tables_are_made()
        {
            await _source.ExecAsync("CREATE TABLE a (id NUMBER)", "INSERT INTO a VALUES (1)", "CREATE TABLE b (id NUMBER)", "CREATE TABLE c (x XMLTYPE)");

            var finished = await ExistingBatch.CopyAsync(_session.Client, _hub, Batch("Create", "A", "B", "C"));

            Assert.Equal(["A: Completed", "B: Completed", "C: Failed"], ExistingBatch.Results(finished));
            Assert.Equal("A,B", await TablesAsync());
        }

        [Fact]
        public async Task The_rows_are_replaced()
        {
            await MakeFamiliesAsync();

            var finished = await ExistingBatch.CopyAsync(_session.Client, _hub, Batch("Replace", "CHILD", "PARENT"));

            Assert.Equal("Completed Deleted -", ExistingBatch.Outcome(finished));
            Assert.Equal("1,2 1", await FamilyAsync());
        }

        [Fact]
        public async Task A_table_from_outside_refuses_it()
        {
            await MakeFamiliesAsync();

            var finished = await ExistingBatch.CopyAsync(_session.Client, _hub, Batch("Replace", "PARENT"));

            var refusal = ExistingBatch.Refusal($"{_target.User}.CHILD", "PARENT");
            Assert.Equal($"Failed Kept {refusal} Nothing was deleted.", ExistingBatch.Outcome(finished));
            Assert.Equal(refusal, await ExistingBatch.CheckAsync(_session.Client, Batch("Replace", "PARENT")));
            Assert.Equal("9 9", await FamilyAsync());
        }

        // The rehearsal of PARENT passes its checks and is undone; CHILD's fails.
        [Fact]
        public async Task A_refused_rehearsal_leaves_nothing_behind()
        {
            await MakeFamiliesAsync();
            await _source.ExecAsync("DROP TABLE child", "CREATE TABLE child (other NUMBER)");

            var finished = await ExistingBatch.CopyAsync(_session.Client, _hub, Batch("Replace", "CHILD", "PARENT"));

            Assert.Equal("Failed Kept The rows of CHILD can't be replaced, so nothing was deleted.", ExistingBatch.Outcome(finished));
            Assert.Equal("9 9", await FamilyAsync());
            Assert.Equal("CHILD,PARENT", await TablesAsync());
        }

        // While another session has a table: nothing is deleted, and the answer comes.
        [Fact]
        public async Task A_locked_table_keeps_all_rows()
        {
            await MakeFamiliesAsync();
            await using var holder = await _target.OpenAsync();
            _ = holder.BeginTransaction();
            await OracleTestSchema.ExecAsync(holder, "LOCK TABLE parent IN EXCLUSIVE MODE");

            var finished = await ExistingBatch.CopyAsync(_session.Client, _hub, Batch("Replace", "CHILD", "PARENT"));

            Assert.StartsWith("Failed Kept ", ExistingBatch.Outcome(finished));
            Assert.Equal("9 9", await FamilyAsync());
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleTableCopyApiTestsOnFree : OracleTableCopyApiTests
    {
        public OracleTableCopyApiTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleTableCopyApiTestsOnXe : OracleTableCopyApiTests
    {
        public OracleTableCopyApiTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
