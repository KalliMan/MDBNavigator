using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Replacing the rows of tables on the other server types: that their keys are read, that the rehearsal leaves nothing behind, and
    // what only one of them does. PostgreSQL, and all that is the same everywhere, is in TableCopyBatchExistingTests. child refers to
    // parent everywhere; the source's rows are parent 1 and 2 and child 1, the target's own are parent 9 and child 9.
    internal static class ExistingBatch
    {
        public static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(90);

        public static Dictionary<string, object?> Body(string connectionId, string sourceDatabase, string targetDatabase, string sourceSchema, string targetSchema, string[] tables) => new()
        {
            ["copyId"] = Guid.NewGuid().ToString(),
            ["sourceConnectionId"] = connectionId, ["sourceDatabase"] = sourceDatabase, ["sourceSchema"] = sourceSchema,
            ["targetConnectionId"] = connectionId, ["targetDatabase"] = targetDatabase, ["targetSchema"] = targetSchema,
            ["tables"] = tables, ["mode"] = "Replace"
        };

        public static async Task<JsonElement> CopyAsync(HttpClient client, HubListener hub, Dictionary<string, object?> body, TimeSpan? timeout = null)
        {
            await client.PostAsJsonAsync("/api/tableCopy/batch", body).ShouldBeAsync(HttpStatusCode.Accepted);
            return await hub.WaitForCopyBatchFinishedAsync((string)body["copyId"]!, timeout ?? CopyTimeout);
        }

        public static async Task<string?> CheckAsync(HttpClient client, Dictionary<string, object?> body)
            => (await (await client.PostAsJsonAsync("/api/tableCopy/batch/check", body).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync()).GetProperty("refusal").GetString();

        public static string? Text(JsonElement element, string property) => element.GetProperty(property).GetString();

        // "Completed Deleted -": status, oldRows and error.
        public static string Outcome(JsonElement finished) => $"{Text(finished, "status")} {Text(finished, "oldRows")} {Text(finished, "error") ?? "-"}";

        public static string[] Results(JsonElement finished)
            => [.. finished.GetProperty("tables").EnumerateArray().Select(table => $"{Text(table, "table")}: {Text(table, "status")}")];

        public static string Refusal(string from, string to)
            => $"{from} refers to {to} and isn't picked, so the rows of {to} can't be replaced. Pick it too, or leave {to} out.";
    }

    [Collection(SqlServerCollection.Name)]
    public sealed class SqlServerTableCopyBatchExistingTests : IAsyncLifetime
    {
        private readonly SqlServerAppFixture _fixture;
        private readonly string _database = $"existing_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _connectionId = "";

        public SqlServerTableCopyBatchExistingTests(SqlServerAppFixture fixture) => _fixture = fixture;

        public async Task InitializeAsync()
        {
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _connectionId = await _fixture.ConnectAsync(_session);
            _hub = await _session.ListenAsync();
            await RunAsync($"CREATE DATABASE {_database}", SqlServerAppFixture.Database);
            await RunAsync("CREATE SCHEMA s");
            await RunAsync("CREATE SCHEMA t");
            await RunAsync("""
                CREATE TABLE s.parent (id int PRIMARY KEY); CREATE TABLE s.child (id int PRIMARY KEY, up int REFERENCES s.parent (id));
                CREATE TABLE t.parent (id int PRIMARY KEY); CREATE TABLE t.child (id int PRIMARY KEY, up int REFERENCES t.parent (id));
                INSERT s.parent VALUES (1), (2); INSERT s.child VALUES (1, 2);
                INSERT t.parent VALUES (9); INSERT t.child VALUES (9, 9);
                """);
        }

        public async Task DisposeAsync()
        {
            await RunAsync($"SET DEADLOCK_PRIORITY HIGH; ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {_database};", SqlServerAppFixture.Database);
            await _hub.DisposeAsync();
            _session.Dispose();
        }

        private async Task<QueryRun> RunAsync(string sql, string? database = null)
        {
            var run = await SqlServerAppFixture.RunAsync(_session, _connectionId, sql, _hub, database ?? _database);
            Assert.True(run.Finished.GetProperty("status").GetString() == "Completed", $"Setup failed: {run.Finished.GetProperty("error")}");
            return run;
        }

        private async Task<string> TargetAsync()
            => (await RunAsync("""
                SELECT CONCAT((SELECT STRING_AGG(id, ',') WITHIN GROUP (ORDER BY id) FROM t.parent), ' ',
                              (SELECT STRING_AGG(id, ',') WITHIN GROUP (ORDER BY id) FROM t.child))
                """)).Batches[0].GetProperty("rows")[0][0].ToString();

        private Dictionary<string, object?> Body(params string[] tables) => ExistingBatch.Body(_connectionId, _database, _database, "s", "t", tables);

        private Task<JsonElement> ReplaceAsync() => ExistingBatch.CopyAsync(_session.Client, _hub, Body("child", "parent"));

        [Fact]
        public async Task The_rows_are_replaced()
        {
            var finished = await ReplaceAsync();

            Assert.Equal("Completed Deleted -", ExistingBatch.Outcome(finished));
            Assert.Equal("1,2 1", await TargetAsync());
        }

        [Fact]
        public async Task A_table_from_outside_refuses_it()
        {
            var finished = await ExistingBatch.CopyAsync(_session.Client, _hub, Body("parent"));

            var refusal = ExistingBatch.Refusal("t.child", "parent");
            Assert.Equal($"Failed Kept {refusal} Nothing was deleted.", ExistingBatch.Outcome(finished));
            Assert.Equal(refusal, await ExistingBatch.CheckAsync(_session.Client, Body("parent")));
            Assert.Equal("9 9", await TargetAsync());
        }

        // The rehearsal of child passes its checks and is undone; parent's fails.
        [Fact]
        public async Task A_refused_rehearsal_leaves_nothing_behind()
        {
            await RunAsync("ALTER TABLE s.parent ADD extra int; DROP TABLE s.child; CREATE TABLE s.child (other int);");

            var finished = await ReplaceAsync();

            Assert.Equal("Failed Kept The rows of child can't be replaced, so nothing was deleted.", ExistingBatch.Outcome(finished));
            Assert.Equal("9 9", await TargetAsync());
        }

        [Theory]
        [InlineData("ROLLBACK TRANSACTION", "The transaction ended in the trigger. The batch has been aborted. Nothing was deleted.")]
        [InlineData("BEGIN ROLLBACK TRANSACTION; BEGIN TRANSACTION; END", "A trigger of parent rolled the deletion back. Nothing was deleted.")]
        public async Task A_trigger_that_rolls_back_keeps_the_rows(string body, string error)
        {
            await RunAsync($"CREATE TRIGGER t.stops ON t.parent FOR DELETE AS {body}");

            var finished = await ReplaceAsync();

            // SQL Server's own error has its number in front.
            Assert.StartsWith("Failed Kept ", ExistingBatch.Outcome(finished));
            Assert.EndsWith(error, ExistingBatch.Outcome(finished));
            Assert.Null(ExistingBatch.Text(finished, "errorCode"));
            Assert.Equal("9 9", await TargetAsync());
        }

        [Fact]
        public async Task A_trigger_that_commits_leaves_the_outcome_unknown()
        {
            await RunAsync("CREATE TRIGGER t.commits ON t.parent FOR DELETE AS WHILE @@TRANCOUNT > 0 COMMIT TRANSACTION;");

            var finished = await ReplaceAsync();

            Assert.Equal(("Failed", "Unknown", "OutcomeUnknown"),
                (ExistingBatch.Text(finished, "status"), ExistingBatch.Text(finished, "oldRows"), ExistingBatch.Text(finished, "errorCode")));
            Assert.Contains("isn't known whether the old rows are gone", ExistingBatch.Text(finished, "error"));
            Assert.Equal(["child: NotStarted", "parent: NotStarted"], ExistingBatch.Results(finished));
        }
    }

    public abstract class MySqlTableCopyBatchExistingTests : IAsyncLifetime
    {
        private readonly MySqlServerFixture _fixture;
        private readonly MySqlCopyServer _server;
        private readonly string _source = $"from_{Guid.NewGuid():N}";
        private readonly string _target = $"to_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _connectionId = "";

        protected MySqlTableCopyBatchExistingTests(MySqlServerFixture fixture)
        {
            _fixture = fixture;
            _server = new MySqlCopyServer(fixture.Host, fixture.Port, fixture.IsMariaDb);
        }

        public async Task InitializeAsync()
        {
            foreach (var database in new[] { _source, _target })
            {
                await _server.ExecAsync("", $"CREATE DATABASE {database}");
                await _server.ExecAsync(database, "CREATE TABLE parent (id int PRIMARY KEY); CREATE TABLE child (id int PRIMARY KEY, up int, FOREIGN KEY (up) REFERENCES parent (id))");
            }
            await _server.ExecAsync(_source, "INSERT INTO parent VALUES (1), (2); INSERT INTO child VALUES (1, 2)");
            await _server.ExecAsync(_target, "INSERT INTO parent VALUES (9); INSERT INTO child VALUES (9, 9)");
            (_session, _, _) = await _fixture.App.NewUserAsync();
            _connectionId = await _fixture.ConnectAsync(_session);
            _hub = await _session.ListenAsync();
        }

        public async Task DisposeAsync()
        {
            await _server.ExecAsync("", $"DROP DATABASE {_source}; DROP DATABASE {_target}");
            await _hub.DisposeAsync();
            _session.Dispose();
        }

        private Dictionary<string, object?> Body(params string[] tables) => ExistingBatch.Body(_connectionId, _source, _target, _source, _target, tables);

        private Task<JsonElement> ReplaceAsync(params string[] tables) => ExistingBatch.CopyAsync(_session.Client, _hub, Body(tables));

        private Task<string> IdsAsync(string table) => _server.TextAsync(_target, $"SELECT COALESCE(GROUP_CONCAT(id ORDER BY id), '') FROM {table}");

        private async Task<string> TargetAsync() => $"{await IdsAsync("parent")} {await IdsAsync("child")}";

        // With what a copy that isn't finished is called.
        private Task<string> TablesAsync()
            => _server.TextAsync("", $"SELECT GROUP_CONCAT(TABLE_NAME ORDER BY TABLE_NAME) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{_target}'");

        [Fact]
        public async Task The_rows_are_replaced()
        {
            var finished = await ReplaceAsync("child", "parent");

            Assert.Equal("Completed Deleted -", ExistingBatch.Outcome(finished));
            Assert.Equal("1,2 1", await TargetAsync());
        }

        [Fact]
        public async Task A_table_from_outside_refuses_it()
        {
            var finished = await ReplaceAsync("parent");

            var refusal = ExistingBatch.Refusal($"{_target}.child", "parent");
            Assert.Equal($"Failed Kept {refusal} Nothing was deleted.", ExistingBatch.Outcome(finished));
            Assert.Equal(refusal, await ExistingBatch.CheckAsync(_session.Client, Body("parent")));
            Assert.Equal("9 9", await TargetAsync());
        }

        [Fact]
        public async Task A_refused_rehearsal_leaves_nothing_behind()
        {
            await _server.ExecAsync(_source, "DROP TABLE child; CREATE TABLE child (other int)");

            var finished = await ReplaceAsync("child", "parent");

            Assert.Equal("Failed Kept The rows of child can't be replaced, so nothing was deleted.", ExistingBatch.Outcome(finished));
            Assert.Equal("9 9", await TargetAsync());
            Assert.Equal("child,parent", await TablesAsync());
        }

        [Fact]
        public async Task A_table_that_cant_undo_a_deletion_is_refused()
        {
            foreach (var database in new[] { _source, _target })
            {
                await _server.ExecAsync(database, "CREATE TABLE isam (id int) ENGINE=MyISAM; INSERT INTO isam VALUES (5)");
            }

            var finished = await ReplaceAsync("child", "parent", "isam");

            // The rehearsal refuses it already, before there is anything to delete.
            Assert.Equal("Failed Kept The rows of isam can't be replaced, so nothing was deleted.", ExistingBatch.Outcome(finished));
            Assert.Contains("storage engine MyISAM", ExistingBatch.Text(finished.GetProperty("tables")[2], "error"));
            Assert.Equal("9 9", await TargetAsync());
            Assert.Equal("5", await IdsAsync("isam"));
        }

        // InnoDB checks a key row by row: the later rows, which point to the earlier ones, have to go first.
        [Fact]
        public async Task A_table_that_refers_to_itself_is_replaced()
        {
            foreach (var database in new[] { _source, _target })
            {
                await _server.ExecAsync(database, "CREATE TABLE tree (id int PRIMARY KEY, up int, FOREIGN KEY (up) REFERENCES tree (id))");
            }
            await _server.ExecAsync(_source, "INSERT INTO tree VALUES (1, NULL), (2, 1)");
            await _server.ExecAsync(_target, "INSERT INTO tree VALUES (7, NULL), (8, 7), (9, 8)");

            var finished = await ReplaceAsync("tree");

            Assert.Equal("Completed Deleted -", ExistingBatch.Outcome(finished));
            Assert.Equal("1,2", await IdsAsync("tree"));
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlTableCopyBatchExistingTestsOnMySql : MySqlTableCopyBatchExistingTests
    {
        public MySqlTableCopyBatchExistingTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlTableCopyBatchExistingTestsOnMariaDb : MySqlTableCopyBatchExistingTests
    {
        public MySqlTableCopyBatchExistingTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }

    // No container.
    public sealed class SqliteTableCopyBatchExistingTests : IAsyncLifetime
    {
        private const string Source = "shop.db";
        private const string Target = "other.db";
        private const string Tables = "create table parent(id integer primary key); create table child(id integer primary key, up references parent(id));";

        private SqliteCopyApp _app = null!;

        public async Task InitializeAsync()
        {
            _app = await SqliteCopyApp.StartAsync(setup: Tables + "insert into parent values (1), (2); insert into child values (1, 2);");
            _app.Exec(Tables + "insert into parent values (9); insert into child values (9, 9);", Target);
        }

        public async Task DisposeAsync() => await _app.DisposeAsync();

        private static Dictionary<string, object?> Body(SqliteCopyApp app, params string[] tables)
            => ExistingBatch.Body(app.Sqlite.ConnectionId, Source, Target, "main", "main", tables);

        private Task<JsonElement> ReplaceAsync(TimeSpan? timeout = null, params string[] tables)
            => ExistingBatch.CopyAsync(_app.Client, _app.Hub, Body(_app, tables), timeout);

        private string Rows(SqliteCopyApp app)
            => app.Ask("select (select group_concat(id order by id) from parent) || ' ' || (select group_concat(id order by id) from child)", Target);

        [Fact]
        public async Task The_rows_are_replaced()
        {
            var finished = await ReplaceAsync(tables: ["child", "parent"]);

            Assert.Equal("Completed Deleted -", ExistingBatch.Outcome(finished));
            Assert.Equal("1,2 1", Rows(_app));
        }

        [Fact]
        public async Task A_table_from_outside_refuses_it()
        {
            var finished = await ReplaceAsync(tables: ["parent"]);

            var refusal = ExistingBatch.Refusal("main.child", "parent");
            Assert.Equal($"Failed Kept {refusal} Nothing was deleted.", ExistingBatch.Outcome(finished));
            Assert.Equal(refusal, await ExistingBatch.CheckAsync(_app.Client, Body(_app, "parent")));
            Assert.Equal("9 9", Rows(_app));
        }

        // The copy waits for its rows to be taken before it writes the first one, so the rehearsal saves nothing.
        [Fact]
        public async Task A_refused_rehearsal_leaves_nothing_behind()
        {
            _app.Exec("drop table child; create table child(other);");

            var finished = await ReplaceAsync(tables: ["child", "parent"]);

            Assert.Equal("Failed Kept The rows of child can't be replaced, so nothing was deleted.", ExistingBatch.Outcome(finished));
            Assert.Equal("9 9", Rows(_app));
        }

        // Another program reads the file: the rehearsal can write next to it, but the deletion can't be saved. The app waits
        // 30 seconds for that program.
        [Fact]
        public async Task A_deletion_that_cant_be_saved_keeps_the_rows()
        {
            using var reader = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _app.PathOf(Target), Pooling = false }.ConnectionString);
            reader.Open();
            using var transaction = reader.BeginTransaction(deferred: true);
            using (var read = reader.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "select count(*) from parent";
                read.ExecuteScalar();
            }

            var finished = await ReplaceAsync(TimeSpan.FromSeconds(100), "child", "parent");

            Assert.Equal(("Failed", "Kept"), (ExistingBatch.Text(finished, "status"), ExistingBatch.Text(finished, "oldRows")));
            Assert.EndsWith(". Nothing was deleted.", ExistingBatch.Text(finished, "error"));
            transaction.Rollback();
            Assert.Equal("9 9", Rows(_app));
        }

        [Fact]
        public async Task Without_the_right_to_write_it_is_refused()
        {
            await using var app = await SqliteCopyApp.StartAsync(allowWrites: false, setup: Tables);
            app.Exec(Tables + "insert into parent values (9); insert into child values (9, 9);", Target);

            var finished = await ExistingBatch.CopyAsync(app.Client, app.Hub, Body(app, "child", "parent"));

            // The first table that is checked: the one that others refer to.
            Assert.Equal("Failed Kept The rows of parent can't be replaced, so nothing was deleted.", ExistingBatch.Outcome(finished));
            Assert.Equal("Not available for SQLite.", ExistingBatch.Text(finished.GetProperty("tables")[1], "error"));
            Assert.Equal("9 9", Rows(app));
        }
    }
}
