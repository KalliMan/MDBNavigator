using MDBNavigator.API.Tests.Infrastructure;
using Npgsql;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Copy Tables into tables that are there already, against the test container's PostgreSQL: adding rows and replacing them. The
    // other server types are in TableCopyBatchExistingServersTests. Each fact has its own two schemas, a source and a target.
    [Collection(ApiCollection.Name)]
    public sealed class TableCopyBatchExistingTests : IAsyncLifetime
    {
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

        // child refers to parent, in both schemas. The source's rows and the target's own differ.
        private const string ParentAndChild = """
            create table @S.parent (id int primary key, v text);
            create table @S.child (id int primary key, up int references @S.parent (id), v text);
            create table @T.parent (id int primary key, v text);
            create table @T.child (id int primary key, up int references @T.parent (id), v text);
            insert into @S.parent values (1, 'one'), (2, 'two');
            insert into @S.child values (1, 2, 'c');
            insert into @T.parent values (9, 'old');
            insert into @T.child values (9, 9, 'old');
            """;

        private readonly AppFixture _fixture;
        private readonly string _source = $"from_{Guid.NewGuid():N}";
        private readonly string _target = $"to_{Guid.NewGuid():N}";
        private ApiSession _session = null!;
        private HubListener _hub = null!;
        private string _connectionId = "";

        public TableCopyBatchExistingTests(AppFixture fixture) => _fixture = fixture;

        public async Task InitializeAsync()
        {
            (_session, _, _) = await _fixture.NewUserAsync();
            _connectionId = await _session.ConnectAsync();
            _hub = await _session.ListenAsync();
            await SqlAsync("create schema @S; create schema @T;");
        }

        public async Task DisposeAsync()
        {
            await _hub.DisposeAsync();
            _session.Dispose();
            await SqlAsync("drop schema @S cascade; drop schema @T cascade;");
        }

        // ---- Helpers ----

        private async Task<NpgsqlConnection> OpenAsync()
        {
            var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
            {
                Host = _fixture.PgHost, Port = _fixture.PgPort, Username = AppFixture.PgUser, Password = AppFixture.PgPassword,
                Database = AppFixture.Database, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        // @S and @T in the text are the two schemas.
        private string Named(string sql) => sql.Replace("@S", _source).Replace("@T", _target);

        private async Task SqlAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = new NpgsqlCommand(Named(sql), connection);
            await command.ExecuteNonQueryAsync();
        }

        private async Task<string> TextAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = new NpgsqlCommand(Named(sql), connection);
            return (await command.ExecuteScalarAsync())?.ToString() ?? "";
        }

        // "1,9" for the ids of a table's rows.
        private Task<string> IdsAsync(string table) => TextAsync($"select coalesce(string_agg(id::text, ',' order by id), '') from {table}");

        private async Task<string> TargetAsync() => $"{await IdsAsync("@T.parent")} {await IdsAsync("@T.child")}";

        private Dictionary<string, object?> Body(string mode, params string[] tables) => new()
        {
            ["copyId"] = Guid.NewGuid().ToString(),
            ["sourceConnectionId"] = _connectionId, ["sourceDatabase"] = AppFixture.Database, ["sourceSchema"] = _source,
            ["targetConnectionId"] = _connectionId, ["targetDatabase"] = AppFixture.Database, ["targetSchema"] = _target,
            ["tables"] = tables, ["mode"] = mode
        };

        private async Task<string> StartAsync(Dictionary<string, object?> body)
        {
            await _session.Client.PostAsJsonAsync("/api/tableCopy/batch", body).ShouldBeAsync(HttpStatusCode.Accepted);
            return (string)body["copyId"]!;
        }

        private async Task<(string CopyId, JsonElement Finished)> CopyAsync(string mode, params string[] tables)
        {
            var copyId = await StartAsync(Body(mode, tables));
            return (copyId, await _hub.WaitForCopyBatchFinishedAsync(copyId, CopyTimeout));
        }

        private async Task<string?> CheckAsync(params string[] tables)
        {
            var answer = await (await _session.Client.PostAsJsonAsync("/api/tableCopy/batch/check", Body("Replace", tables)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            return answer.GetProperty("refusal").GetString();
        }

        private static string? Text(JsonElement element, string property) => element.GetProperty(property).GetString();

        private static string[] Results(JsonElement finished)
            => [.. finished.GetProperty("tables").EnumerateArray().Select(table => $"{Text(table, "table")}: {Text(table, "status")}")];

        private static JsonElement Result(JsonElement finished, int index) => finished.GetProperty("tables")[index];

        // A Replace that deleted nothing: what it says, and that no row of the target changed.
        private async Task AssertRefusedAsync(JsonElement finished, string error, string rows = "9 9")
        {
            Assert.Equal(("Failed", error, "Kept"), (Text(finished, "status"), Text(finished, "error"), Text(finished, "oldRows")));
            Assert.Equal(rows, await TargetAsync());
        }

        // ---- Add the rows ----

        [Fact]
        public async Task Rows_are_added_in_the_order_that_the_keys_need()
        {
            await SqlAsync(ParentAndChild);

            var (copyId, finished) = await CopyAsync("Append", "child", "parent");

            Assert.Equal("Completed", Text(finished, "status"));
            Assert.Equal(["child: Completed", "parent: Completed"], Results(finished));
            Assert.Equal((null, null, null), (Text(finished, "error"), Text(finished, "errorCode"), Text(finished, "oldRows")));
            Assert.Equal("1,2,9 1,9", await TargetAsync());
            Assert.Equal([1, 0], _hub.CopyBatchTables(copyId).Select(message => message.GetProperty("index").GetInt32()));
        }

        [Fact]
        public async Task A_mode_that_is_left_out_makes_new_tables()
        {
            await SqlAsync(ParentAndChild);
            var body = Body("Create", "parent");
            body.Remove("mode");

            var finished = await _hub.WaitForCopyBatchFinishedAsync(await StartAsync(body), CopyTimeout);

            Assert.Contains("already exists", Text(Result(finished, 0), "error"));
            Assert.Null(Text(finished, "oldRows"));
        }

        // ---- Replace the rows ----

        [Fact]
        public async Task The_target_gets_exactly_the_sources_rows()
        {
            await SqlAsync(ParentAndChild);

            var (copyId, finished) = await CopyAsync("Replace", "child", "parent");

            Assert.Equal(("Completed", "Deleted", null), (Text(finished, "status"), Text(finished, "oldRows"), Text(finished, "error")));
            Assert.Equal(["child: Completed", "parent: Completed"], Results(finished));
            Assert.Equal("1,2 1", await TargetAsync());
            // Each step once, one after the other.
            var steps = new List<string>();
            foreach (var step in _hub.CopyBatchProgress(copyId).Select(progress => Text(progress, "step")!))
            {
                if (steps.LastOrDefault() != step)
                {
                    steps.Add(step);
                }
            }
            Assert.Equal(["Checking", "Emptying", "Copying"], steps);
        }

        [Fact]
        public async Task Tables_in_a_circle_are_refused()
        {
            await SqlAsync(ParentAndChild + "alter table @S.parent add up int; alter table @T.parent add up int references @T.child (id);");

            var (_, finished) = await CopyAsync("Replace", "parent", "child");

            const string circle = "parent and child refer to each other through foreign keys, so their rows can't be replaced here.";
            await AssertRefusedAsync(finished, circle + " Nothing was deleted.");
            Assert.Equal(["parent: NotStarted", "child: NotStarted"], Results(finished));
            Assert.Equal(circle, await CheckAsync("parent", "child"));
        }

        [Theory]
        [InlineData("@T")]
        [InlineData("@T_other")]
        public async Task A_table_from_outside_refuses_it_although_it_would_cascade(string schema)
        {
            await SqlAsync(ParentAndChild + (schema == "@T" ? "" : "create schema @T_other;")
                + $"create table {schema}.outsider (id int, up int references @T.parent (id) on delete cascade); insert into {schema}.outsider values (1, 9);");
            try
            {
                var (_, finished) = await CopyAsync("Replace", "child", "parent");

                var refusal = Named($"{schema}.outsider refers to parent and isn't picked, so the rows of parent can't be replaced. Pick it too, or leave parent out.");
                await AssertRefusedAsync(finished, refusal + " Nothing was deleted.");
                Assert.Equal("1", await TextAsync($"select count(*) from {schema}.outsider"));
                Assert.Equal(refusal, await CheckAsync("child", "parent"));
                Assert.Equal("9 9", await TargetAsync());
            }
            finally
            {
                await SqlAsync("drop schema if exists @T_other cascade");
            }
        }

        [Fact]
        public async Task A_table_that_is_missing_in_the_source_deletes_nothing()
        {
            await SqlAsync(ParentAndChild + "create table @T.extra (id int); insert into @T.extra values (5);");

            var (copyId, finished) = await CopyAsync("Replace", "parent", "child", "extra");

            await AssertRefusedAsync(finished, "The rows of extra can't be replaced, so nothing was deleted.");
            Assert.Equal(["parent: NotStarted", "child: NotStarted", "extra: Failed"], Results(finished));
            Assert.Contains("was not found", Text(Result(finished, 2), "error"));
            Assert.Equal(2, _hub.CopyBatchTables(copyId).Single().GetProperty("index").GetInt32());
            Assert.Equal("5", await IdsAsync("@T.extra"));
        }

        [Fact]
        public async Task Tables_without_a_column_in_common_delete_nothing()
        {
            await SqlAsync(ParentAndChild + "create table @S.x (a int); create table @T.x (b int); insert into @T.x values (5);");

            var (_, finished) = await CopyAsync("Replace", "parent", "child", "x");

            await AssertRefusedAsync(finished, "The rows of x can't be replaced, so nothing was deleted.");
            Assert.Contains("no column names in common", Text(Result(finished, 2), "error"));
        }

        [Fact]
        public async Task A_second_connection_to_the_same_tables_deletes_nothing()
        {
            await SqlAsync(ParentAndChild);
            var body = Body("Replace", "parent", "child");
            body["targetConnectionId"] = await _session.ConnectAsync();
            body["targetSchema"] = _source;

            var finished = await _hub.WaitForCopyBatchFinishedAsync(await StartAsync(body), CopyTimeout);

            Assert.Equal(("Failed", "The rows of parent can't be replaced, so nothing was deleted.", "Kept"),
                (Text(finished, "status"), Text(finished, "error"), Text(finished, "oldRows")));
            Assert.Equal("A table can't be copied into itself.", Text(Result(finished, 0), "error"));
            Assert.Equal("1,2 1", $"{await IdsAsync("@S.parent")} {await IdsAsync("@S.child")}");
        }

        [Fact]
        public async Task A_trigger_that_keeps_a_row_undoes_the_whole_deletion()
        {
            await SqlAsync(ParentAndChild + """
                create function @T.keep() returns trigger language plpgsql as $$ begin return null; end $$;
                create trigger keep before delete on @T.parent for each row execute function @T.keep();
                """);

            var (_, finished) = await CopyAsync("Replace", "parent", "child");

            await AssertRefusedAsync(finished, "Rows of parent stayed after they were deleted: a trigger may keep them. Nothing was deleted.");
        }

        [Fact]
        public async Task A_key_added_after_the_check_is_seen_by_the_copy()
        {
            await SqlAsync(ParentAndChild);
            Assert.Null(await CheckAsync("child", "parent"));
            await SqlAsync("create table @T.later (up int references @T.parent (id));");

            var (_, finished) = await CopyAsync("Replace", "child", "parent");

            await AssertRefusedAsync(finished,
                $"{_target}.later refers to parent and isn't picked, so the rows of parent can't be replaced. Pick it too, or leave parent out. Nothing was deleted.");
        }

        [Fact]
        public async Task A_value_that_does_not_fit_leaves_its_table_empty()
        {
            await SqlAsync(ParentAndChild + "update @S.child set v = 'much too long'; alter table @T.child alter v type varchar(3);");

            var (_, finished) = await CopyAsync("Replace", "child", "parent");

            Assert.Equal(("Failed", "Deleted", null), (Text(finished, "status"), Text(finished, "oldRows"), Text(finished, "error")));
            Assert.Equal(["child: Failed", "parent: Completed"], Results(finished));
            Assert.Equal("1,2 ", await TargetAsync());
        }

        // Two million rows, so that the copy can be stopped after the deletion.
        [Fact]
        public async Task A_stop_while_copying_leaves_that_table_empty()
        {
            await SqlAsync("""
                create table @S.big as select g as id, repeat('x', 100) as v from generate_series(1, 2000000) g;
                create table @T.big (id int, v text); insert into @T.big values (0, 'old');
                """);
            var copyId = await StartAsync(Body("Replace", "big"));
            Assert.NotNull(await _hub.WaitForCopyBatchProgressAsync(copyId,
                progress => Text(progress, "step") == "Copying" && progress.GetProperty("rowsCopied").GetInt64() > 0, CopyTimeout));

            await _session.Client.PostAsync($"/api/tableCopy/cancel/{copyId}", null).ShouldBeAsync(HttpStatusCode.NoContent);

            var finished = await _hub.WaitForCopyBatchFinishedAsync(copyId, StopTimeout);
            Assert.Equal(("Cancelled", "Deleted", null), (Text(finished, "status"), Text(finished, "oldRows"), Text(finished, "error")));
            Assert.Equal(["big: Cancelled"], Results(finished));
            Assert.Equal("0", await TextAsync("select count(*) from @T.big"));
        }

        [Fact]
        public async Task A_stop_while_the_rows_are_deleted_keeps_them()
        {
            await SqlAsync(ParentAndChild);
            await using var holder = await OpenAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await using (var hold = new NpgsqlCommand($"lock table {_target}.parent in share mode", holder, transaction))
            {
                await hold.ExecuteNonQueryAsync();
            }
            var copyId = await StartAsync(Body("Replace", "child", "parent"));
            Assert.NotNull(await _hub.WaitForCopyBatchProgressAsync(copyId, progress => Text(progress, "step") == "Emptying", CopyTimeout));
            // A long DELETE reports nothing by itself, and the progress goes on all the same.
            var deadline = DateTime.UtcNow + CopyTimeout;
            while (_hub.CopyBatchProgress(copyId).Count(progress => Text(progress, "step") == "Emptying") < 3 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }
            Assert.True(_hub.CopyBatchProgress(copyId).Count(progress => Text(progress, "step") == "Emptying") >= 3);

            await _session.Client.PostAsync($"/api/tableCopy/cancel/{copyId}", null).ShouldBeAsync(HttpStatusCode.NoContent);

            var finished = await _hub.WaitForCopyBatchFinishedAsync(copyId, StopTimeout);
            Assert.Equal(("Cancelled", "Kept", null), (Text(finished, "status"), Text(finished, "oldRows"), Text(finished, "error")));
            Assert.Equal(["child: NotStarted", "parent: NotStarted"], Results(finished));
            await transaction.RollbackAsync();
            Assert.Equal("9 9", await TargetAsync());
        }

        [Fact]
        public async Task A_partitioned_table_is_emptied_with_its_partitions_and_an_inherited_one_is_not()
        {
            await SqlAsync("""
                create table @S.p (id int); create table @S.t (id int);
                create table @T.p (id int) partition by range (id);
                create table @T.p1 partition of @T.p for values from (0) to (10);
                create table @T.p2 partition of @T.p for values from (10) to (20);
                create table @T.t (id int); create table @T.t_more () inherits (@T.t);
                insert into @S.p values (3); insert into @S.t values (4);
                insert into @T.p values (1), (11); insert into @T.t values (5); insert into @T.t_more values (6);
                """);

            var (_, finished) = await CopyAsync("Replace", "p", "t");

            Assert.Equal("Completed", Text(finished, "status"));
            Assert.Equal("3", await IdsAsync("@T.p"));
            Assert.Equal("4", await IdsAsync("only @T.t"));
            Assert.Equal("6", await IdsAsync("@T.t_more"));
        }

        // The key is declared on the partitioned table, so the catalog doesn't name the partition that would lose the rows.
        private const string PartitionWithAKey = """
            create table @S.p1 (id int primary key);
            create table @S.x (id int primary key, up int);
            create table @T.p (id int primary key) partition by range (id);
            create table @T.p1 partition of @T.p for values from (0) to (10);
            create table @T.x (id int primary key, up int references @T.p (id) on delete cascade);
            insert into @S.p1 values (1), (2); insert into @S.x values (1, 2);
            insert into @T.p values (5); insert into @T.x values (9, 5);
            """;

        [Fact]
        public async Task A_key_to_the_partitioned_table_refuses_a_partition_although_it_would_cascade()
        {
            await SqlAsync(PartitionWithAKey);
            var refusal = $"{_target}.x refers to p1 and isn't picked, so the rows of p1 can't be replaced. Pick it too, or leave p1 out.";

            Assert.Equal(refusal, await CheckAsync("p1"));
            var (_, finished) = await CopyAsync("Replace", "p1");

            Assert.Equal((refusal + " Nothing was deleted.", "Kept"), (Text(finished, "error"), Text(finished, "oldRows")));
            Assert.Equal("5 9", $"{await IdsAsync("@T.p1")} {await IdsAsync("@T.x")}");
        }

        [Fact]
        public async Task With_that_table_picked_the_partition_is_filled_first()
        {
            await SqlAsync(PartitionWithAKey);

            var (copyId, finished) = await CopyAsync("Replace", "x", "p1");

            Assert.Equal(("Completed", "Deleted"), (Text(finished, "status"), Text(finished, "oldRows")));
            Assert.Equal([1, 0], _hub.CopyBatchTables(copyId).Select(message => message.GetProperty("index").GetInt32()));
            Assert.Equal("1,2 1", $"{await IdsAsync("@T.p1")} {await IdsAsync("@T.x")}");
        }

        // ---- The requests ----

        [Fact]
        public async Task The_check_allows_what_the_keys_allow_and_changes_nothing()
        {
            await SqlAsync(ParentAndChild);

            Assert.Null(await CheckAsync("child", "parent"));
            // The mode of the body says nothing: the check is always a replace's.
            var answer = await (await _session.Client.PostAsJsonAsync("/api/tableCopy/batch/check", Body("Append", "parent"))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal($"{_target}.child refers to parent and isn't picked, so the rows of parent can't be replaced. Pick it too, or leave parent out.",
                Text(answer, "refusal"));
            Assert.Equal("9 9", await TargetAsync());
        }

        [Fact]
        public async Task A_check_of_a_connection_that_is_gone_is_refused_as_a_request()
        {
            var body = Body("Replace", "parent");
            var gone = Guid.NewGuid().ToString();
            body["targetConnectionId"] = gone;

            var answer = await (await _session.Client.PostAsJsonAsync("/api/tableCopy/batch/check", body).ShouldBeAsync(HttpStatusCode.BadRequest)).JsonAsync();

            Assert.Equal(("NotConnected", gone), (Text(answer, "code"), Text(answer, "connectionId")));
        }

        [Fact]
        public async Task A_closed_target_ends_a_replace_before_anything()
        {
            var body = Body("Replace", "parent", "child");
            body["targetConnectionId"] = Guid.NewGuid().ToString();

            var finished = await _hub.WaitForCopyBatchFinishedAsync(await StartAsync(body), CopyTimeout);

            Assert.Equal(("Failed", "NotConnected", "Kept"), (Text(finished, "status"), Text(finished, "errorCode"), Text(finished, "oldRows")));
            Assert.Equal(["parent: NotStarted", "child: NotStarted"], Results(finished));
        }

        // The check's answer doesn't depend on the mode, but its body is read like the others'.
        [Theory]
        [InlineData("batch", "Drop")]
        [InlineData("batch", 7)]
        [InlineData("batch/check", "Drop")]
        [InlineData("batch/review", "Drop")]
        public async Task An_unknown_mode_is_refused(string route, object mode)
        {
            var body = Body("Create", "parent");
            body["mode"] = mode;

            await _session.Client.PostAsJsonAsync($"/api/tableCopy/{route}", body).ShouldBeAsync(HttpStatusCode.BadRequest);
        }
    }

    [Collection(DemoCollection.Name)]
    public class TableCopyBatchCheckGuestTests
    {
        private readonly DemoAppFixture _fixture;

        public TableCopyBatchCheckGuestTests(DemoAppFixture fixture) => _fixture = fixture;

        [Theory]
        [InlineData("batch", "Replace")]
        [InlineData("batch/check", "Replace")]
        public async Task A_guest_is_refused(string route, string mode)
        {
            using var guest = await _fixture.NewGuestAsync();
            var id = Guid.NewGuid().ToString();

            var response = await guest.Client.PostAsJsonAsync($"/api/tableCopy/{route}", new
            {
                copyId = id,
                sourceConnectionId = id, sourceDatabase = "postgres", sourceSchema = "public",
                targetConnectionId = id, targetDatabase = "postgres", targetSchema = "other",
                tables = new[] { "t" },
                mode
            }).ShouldBeAsync(HttpStatusCode.Forbidden);

            Assert.Equal("Not available in the demo.", await response.ErrorMessageAsync());
        }
    }
}
