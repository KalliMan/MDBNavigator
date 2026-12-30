using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The Copy Table endpoints, against the test container's PostgreSQL. Each fact signs in a fresh user and creates its
    // own tables (copy_<guid>) through query runs, so facts share no data. A copy starts with a 202 and ends with a
    // TableCopyFinished hub message, so every fact listens before it posts.
    [Collection(ApiCollection.Name)]
    public class TableCopyTests
    {
        private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

        // Every kind of column the copy treats differently: an identity ALWAYS key, a serial, a default with NOT NULL, a
        // numeric and a bigint (must stay exact), timestamptz, jsonb, an array, text with a tab, a line break and a
        // backslash, bytea, and a generated column.
        private const string StandardTable = """
            create table @T (id int generated always as identity primary key, code serial,
                name varchar(5) not null default 'x', amount numeric(10,2), big bigint, made timestamptz, doc jsonb,
                tags int[], note text, data bytea, total int generated always as (id * 2) stored);
            insert into @T (name, amount, big, made, doc, tags, note, data) values
                ('a', 1.50, 9223372036854775807, '2024-01-02 03:04:05+00', '{"a": 1}', '{1,2}',
                    'tab' || chr(9) || 'x' || chr(10) || 'y' || chr(92) || 'z', '\x00ff'),
                ('b', null, null, null, null, null, null, null),
                ('c', 3, 5, '2025-06-07 08:09:10+02', null, '{}', '', '\x');
            """;

        // 2,000,000 rows of about 110 bytes: a copy that lasts long enough to be stopped. Created once; analyze gives the
        // copy an estimate to show.
        private const string BigTableScript = """
            create table @T as select g as id, repeat('x', 100) as v from generate_series(1, 2000000) g;
            alter table @T add primary key (id);
            analyze @T;
            """;

        private static readonly object BigTableLock = new();
        private static Task<string>? _bigTable;

        private readonly AppFixture _fixture;

        public TableCopyTests(AppFixture fixture) => _fixture = fixture;

        // ---- Helpers ----

        private sealed record Env(ApiSession Session, string ConnectionId, HubListener Hub) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                await Hub.DisposeAsync();
                Session.Dispose();
            }

            // Runs SQL as the connection's user; the test fails when the run does.
            public async Task RunAsync(string sql)
            {
                var run = await Session.RunAsync(ConnectionId, sql, Hub);
                Assert.True(run.Finished.GetProperty("status").GetString() == "Completed", $"Setup failed: {run.Finished.GetProperty("error")}");
            }

            // The first cell of the first row, as text; null for NULL.
            public async Task<string?> ScalarAsync(string sql)
            {
                var run = await Session.RunAsync(ConnectionId, sql, Hub);
                Assert.True(run.Finished.GetProperty("status").GetString() == "Completed", $"Query failed: {run.Finished.GetProperty("error")}");
                var cell = run.Batches[0].GetProperty("rows")[0][0];
                return cell.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => cell.GetString(),
                    _ => cell.GetRawText()
                };
            }

            // Creates a table named copy_<guid> from a script that writes @T for it.
            public async Task<string> NewTableAsync(string script = StandardTable)
            {
                var table = $"copy_{Guid.NewGuid():N}";
                await RunAsync(script.Replace("@T", table));
                return table;
            }

            public async Task<string> NewDatabaseAsync()
            {
                var database = $"copy_{Guid.NewGuid():N}";
                await RunAsync($"create database {database}");
                return database;
            }

            // A second connection of the same account (to the same server).
            public Task<string> ConnectAgainAsync() => Session.ConnectAsync();

            public Task<HttpResponseMessage> PostCopyAsync(string copyId, string sourceTable, string targetTable, string mode = "Create",
                string sourceSchema = "public", string targetSchema = "public", string? targetConnectionId = null,
                string targetDatabase = AppFixture.Database, string? sourceConnectionId = null)
                => Session.Client.PostAsJsonAsync("/api/tableCopy", new
                {
                    copyId,
                    sourceConnectionId = sourceConnectionId ?? ConnectionId,
                    sourceDatabase = AppFixture.Database,
                    sourceSchema,
                    sourceTable,
                    targetConnectionId = targetConnectionId ?? ConnectionId,
                    targetDatabase,
                    targetSchema,
                    targetTable,
                    mode
                });

            // Starts a copy (202) and waits for its TableCopyFinished.
            public async Task<(string CopyId, JsonElement Finished)> CopyAsync(string sourceTable, string targetTable, string mode = "Create",
                string sourceSchema = "public", string targetSchema = "public", string? targetConnectionId = null,
                string targetDatabase = AppFixture.Database)
            {
                var copyId = Guid.NewGuid().ToString();
                await PostCopyAsync(copyId, sourceTable, targetTable, mode, sourceSchema, targetSchema, targetConnectionId, targetDatabase)
                    .ShouldBeAsync(HttpStatusCode.Accepted);
                return (copyId, await Hub.WaitForCopyFinishedAsync(copyId, CopyTimeout));
            }

            public Task<HttpResponseMessage> RowsAsync(string table, string? connectionId = null, string database = AppFixture.Database, string schema = "public")
                => Session.Client.PostAsJsonAsync($"/api/tableData/rows/{connectionId ?? ConnectionId}", new { database, schema, table });

            // The rows as text, one string per row.
            public async Task<string[]> RowsTextAsync(string table, string? connectionId = null, string database = AppFixture.Database, string schema = "public")
            {
                var body = await (await RowsAsync(table, connectionId, database, schema).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                return body.GetProperty("rows").EnumerateArray()
                    .Select(row => string.Join("|", row.GetProperty("values").EnumerateArray()
                        .Select(v => v.ValueKind == JsonValueKind.Null ? "<null>" : v.GetString())))
                    .ToArray();
            }
        }

        private async Task<Env> NewEnvAsync()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            var connectionId = await session.ConnectAsync();
            return new Env(session, connectionId, await session.ListenAsync());
        }

        private static string Status(JsonElement finished) => finished.GetProperty("status").GetString()!;

        private static string Error(JsonElement finished) => finished.GetProperty("error").GetString() ?? "";

        private static string[] Skipped(JsonElement finished)
            => finished.GetProperty("skippedColumns").EnumerateArray().Select(c => c.GetString()!).ToArray();

        // The 2,000,000-row table, created by whichever fact needs it first.
        private Task<string> BigTableAsync(Env env)
        {
            lock (BigTableLock)
            {
                return _bigTable ??= env.NewTableAsync(BigTableScript);
            }
        }

        // ---- Create ----

        [Fact]
        public async Task Create_copies_the_structure_and_every_row_exactly()
        {
            await using var env = await NewEnvAsync();
            var source = await env.NewTableAsync();
            var target = $"copy_{Guid.NewGuid():N}";

            var (copyId, finished) = await env.CopyAsync(source, target);

            Assert.True(Status(finished) == "Completed", $"Copy failed: {Error(finished)}");
            Assert.Equal(3, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Empty(Skipped(finished));
            Assert.Equal(copyId, finished.GetProperty("copyId").GetString());

            // The same rows, value for value (the generated column too: the target works it out to the same number).
            var expected = await env.RowsTextAsync(source);
            Assert.Equal(3, expected.Length);
            Assert.Equal(expected, await env.RowsTextAsync(target));

            // The structure: the primary key, identity ALWAYS, the serial as identity BY DEFAULT, the generated column and the default.
            string Attribute(string column, string what) =>
                $"select {what} from pg_attribute where attrelid = 'public.{target}'::regclass and attname = '{column}'";
            Assert.Equal("id", await env.ScalarAsync(
                $"select string_agg(a.attname, ',') from pg_index i join pg_attribute a on a.attrelid = i.indrelid and a.attnum = any(i.indkey) where i.indrelid = 'public.{target}'::regclass and i.indisprimary"));
            Assert.Equal("a", await env.ScalarAsync(Attribute("id", "attidentity::text")));
            Assert.Equal("d", await env.ScalarAsync(Attribute("code", "attidentity::text")));
            Assert.Equal("0", await env.ScalarAsync(
                $"select count(*) from pg_attrdef where adrelid = 'public.{target}'::regclass and adnum = (select attnum from pg_attribute where attrelid = 'public.{target}'::regclass and attname = 'code')"));
            Assert.Equal("s", await env.ScalarAsync(Attribute("total", "attgenerated::text")));
            Assert.Contains("'x'", await env.ScalarAsync(
                $"select pg_get_expr(adbin, adrelid) from pg_attrdef where adrelid = 'public.{target}'::regclass and adnum = (select attnum from pg_attribute where attrelid = 'public.{target}'::regclass and attname = 'name')"));
            Assert.Equal("true", await env.ScalarAsync(Attribute("name", "attnotnull::text")));

            // The sequences were moved past the copied values: the next insert gets 4 (the highest was 3).
            Assert.Equal("4,4", await env.ScalarAsync(
                $"with i as (insert into {target} (name) values ('y') returning id, code) select id::text || ',' || code::text from i"));
        }

        [Fact]
        public async Task A_copy_reports_progress_first_with_no_rows_and_finishes_last()
        {
            await using var env = await NewEnvAsync();
            var source = await env.NewTableAsync();

            var (copyId, finished) = await env.CopyAsync(source, $"copy_{Guid.NewGuid():N}");

            Assert.Equal("Completed", Status(finished));
            var progress = env.Hub.CopyProgress(copyId);
            Assert.NotEmpty(progress);
            Assert.Equal(0, progress[0].GetProperty("rowsCopied").GetInt64());
            Assert.Equal("TableCopyFinished", env.Hub.CopyArrival(copyId)[^1]);
            Assert.Equal(1, env.Hub.CopyArrival(copyId).Count(name => name == "TableCopyFinished"));
        }

        [Fact]
        public async Task Create_into_another_database_through_another_connection()
        {
            await using var env = await NewEnvAsync();
            var source = await env.NewTableAsync();
            var database = await env.NewDatabaseAsync();
            var second = await env.ConnectAgainAsync();
            var target = $"copy_{Guid.NewGuid():N}";

            var (_, finished) = await env.CopyAsync(source, target, targetConnectionId: second, targetDatabase: database);

            Assert.True(Status(finished) == "Completed", $"Copy failed: {Error(finished)}");
            Assert.Equal(3, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Equal(await env.RowsTextAsync(source), await env.RowsTextAsync(target, second, database));
        }

        [Fact]
        public async Task Create_copies_a_table_with_quoted_names()
        {
            await using var env = await NewEnvAsync();
            var target = $"Copy \"Q\" {Guid.NewGuid():N}";

            // The fixture's sample table: read only here, nobody changes it.
            var (_, finished) = await env.CopyAsync("Mixed Case", target, sourceSchema: "Smoke \"Quoted\"");

            Assert.True(Status(finished) == "Completed", $"Copy failed: {Error(finished)}");
            var columns = await (await env.RowsAsync(target).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal(["Order Id", "Note"], columns.GetProperty("columns").Strings("name"));
        }

        [Fact]
        public async Task A_partitioned_source_is_copied_as_an_ordinary_table_without_an_estimate()
        {
            await using var env = await NewEnvAsync();
            var source = $"copy_{Guid.NewGuid():N}";
            await env.RunAsync($"""
                create table {source} (id int, v text) partition by range (id);
                create table {source}_a partition of {source} for values from (0) to (100);
                create table {source}_b partition of {source} for values from (100) to (200);
                insert into {source} values (1, 'a'), (2, 'b'), (150, 'c');
                analyze {source};
                """);
            var target = $"copy_{Guid.NewGuid():N}";

            var (copyId, finished) = await env.CopyAsync(source, target);

            Assert.True(Status(finished) == "Completed", $"Copy failed: {Error(finished)}");
            Assert.Equal(3, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Equal("r", await env.ScalarAsync($"select relkind::text from pg_class where oid = 'public.{target}'::regclass"));
            // A partitioned table's own row estimate means nothing, so none is sent.
            Assert.All(env.Hub.CopyProgress(copyId), p =>
                Assert.True(!p.TryGetProperty("estimatedRows", out var estimate) || estimate.ValueKind == JsonValueKind.Null));
        }

        // ---- Append ----

        [Fact]
        public async Task Append_matches_columns_by_name_and_leaves_out_the_rest()
        {
            await using var env = await NewEnvAsync();
            var target = await env.NewTableAsync("""
                create table @T (id int generated always as identity primary key, name text, extra text default 'd');
                insert into @T (name) values ('t0');
                """);
            var source = await env.NewTableAsync("""
                create table @T (id int primary key, name text, other int);
                insert into @T values (10, 's1', 1), (11, 's2', 2), (12, 's3', 3);
                """);

            var (_, finished) = await env.CopyAsync(source, target, mode: "Append");

            Assert.True(Status(finished) == "Completed", $"Copy failed: {Error(finished)}");
            Assert.Equal(3, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Equal(["other"], Skipped(finished));
            // The copied ids are the source's: COPY writes an identity ALWAYS column as given. The new rows' extra is its default.
            Assert.Equal(["1|t0|d", "10|s1|d", "11|s2|d", "12|s3|d"], await env.RowsTextAsync(target));
            // The sequence moved past the copied ids.
            Assert.Equal("13", await env.ScalarAsync($"with i as (insert into {target} (name) values ('z') returning id) select id::text from i"));
        }

        // ---- Failures write nothing ----

        [Fact]
        public async Task Create_into_an_existing_name_fails()
        {
            await using var env = await NewEnvAsync();
            var source = await env.NewTableAsync();
            var existing = await env.NewTableAsync("create table @T (a int);");

            var (_, finished) = await env.CopyAsync(source, existing);

            Assert.Equal("Failed", Status(finished));
            Assert.Contains("already exists", Error(finished));
        }

        [Fact]
        public async Task Append_of_a_value_the_column_cannot_take_fails_and_writes_nothing()
        {
            await using var env = await NewEnvAsync();
            var target = await env.NewTableAsync("create table @T (id int primary key, v int); insert into @T values (1, 1);");
            var source = await env.NewTableAsync("create table @T (id int primary key, v text); insert into @T values (2, '5'), (3, 'abc');");

            var (_, finished) = await env.CopyAsync(source, target, mode: "Append");

            Assert.Equal("Failed", Status(finished));
            Assert.Contains("invalid input syntax for type integer", Error(finished));
            Assert.Equal(["1|1"], await env.RowsTextAsync(target));
        }

        // A deferred trigger runs during the commit. When it fails, PostgreSQL has undone everything; when the server ends the
        // connection there, nobody can say what became of the commit.
        [Theory]
        [InlineData("raise exception 'my rule'", null, "my rule")]
        [InlineData("perform pg_terminate_backend(pg_backend_pid())", "OutcomeUnknown", "so it isn't known whether it was")]
        public async Task A_commit_that_fails_says_whether_anything_was_written(string action, string? errorCode, string error)
        {
            await using var env = await NewEnvAsync();
            var source = await env.NewTableAsync("create table @T (id int); insert into @T values (2);");
            var target = await env.NewTableAsync("create table @T (id int); insert into @T values (1);");
            await env.RunAsync($"create function {target}_f() returns trigger language plpgsql as $$ begin {action}; return null; end $$;"
                + $" create constraint trigger tr after insert on {target} deferrable initially deferred for each row execute function {target}_f();");

            var (_, finished) = await env.CopyAsync(source, target, mode: "Append");

            Assert.Equal("Failed", Status(finished));
            Assert.Equal(errorCode, finished.GetProperty("errorCode").GetString());
            Assert.Contains(error, Error(finished));
            Assert.Equal(["1"], await env.RowsTextAsync(target));
        }

        [Fact]
        public async Task A_type_the_target_database_lacks_fails_and_no_table_is_left()
        {
            await using var env = await NewEnvAsync();
            var enumType = $"copy_{Guid.NewGuid():N}";
            // The enum exists in the first database only.
            var source = await env.NewTableAsync($"create type {enumType} as enum ('a', 'b'); create table @T (id int primary key, kind {enumType}); insert into @T values (1, 'a');");
            var database = await env.NewDatabaseAsync();
            var second = await env.ConnectAgainAsync();
            var target = $"copy_{Guid.NewGuid():N}";

            var (_, finished) = await env.CopyAsync(source, target, targetConnectionId: second, targetDatabase: database);

            Assert.Equal("Failed", Status(finished));
            Assert.Contains("does not exist", Error(finished));
            // Not even the table was left behind.
            await env.RowsAsync(target, second, database).ShouldBeAsync(HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task A_missing_source_table_fails()
        {
            await using var env = await NewEnvAsync();

            var (_, finished) = await env.CopyAsync($"copy_{Guid.NewGuid():N}", $"copy_{Guid.NewGuid():N}");

            Assert.Equal("Failed", Status(finished));
            Assert.Contains("was not found", Error(finished));
        }

        [Fact]
        public async Task Append_into_a_missing_table_fails()
        {
            await using var env = await NewEnvAsync();
            var source = await env.NewTableAsync();

            var (_, finished) = await env.CopyAsync(source, $"copy_{Guid.NewGuid():N}", mode: "Append");

            Assert.Equal("Failed", Status(finished));
            Assert.Contains("was not found", Error(finished));
        }

        [Fact]
        public async Task Append_with_no_column_in_common_fails()
        {
            await using var env = await NewEnvAsync();
            var source = await env.NewTableAsync("create table @T (a int); insert into @T values (1);");
            var target = await env.NewTableAsync("create table @T (b int);");

            var (_, finished) = await env.CopyAsync(source, target, mode: "Append");

            Assert.Equal("Failed", Status(finished));
            Assert.Contains("no column names in common", Error(finished));
            Assert.Empty(await env.RowsTextAsync(target));
        }

        // ---- Request checks ----

        [Fact]
        public async Task A_table_cannot_be_copied_into_itself()
        {
            await using var env = await NewEnvAsync();

            var response = await env.PostCopyAsync(Guid.NewGuid().ToString(), "t", "t", mode: "Append").ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("into itself", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_bad_request_is_refused_before_anything_starts()
        {
            await using var env = await NewEnvAsync();

            await env.PostCopyAsync(Guid.NewGuid().ToString(), "t", "").ShouldBeAsync(HttpStatusCode.BadRequest);
            var tooLong = await env.PostCopyAsync(Guid.NewGuid().ToString(), "t", new string('x', 64)).ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("at most 63", await tooLong.ErrorMessageAsync());
            await env.PostCopyAsync(Guid.NewGuid().ToString(), "t", "u", mode: "Replace").ShouldBeAsync(HttpStatusCode.BadRequest);
            // 63 characters are fine (the copy then fails: no such source table).
            await env.PostCopyAsync(Guid.NewGuid().ToString(), "t", new string('x', 63)).ShouldBeAsync(HttpStatusCode.Accepted);
        }

        [Fact]
        public async Task An_unknown_target_connection_is_accepted_and_then_fails_as_not_connected()
        {
            await using var env = await NewEnvAsync();
            var source = await env.NewTableAsync();

            var (_, finished) = await env.CopyAsync(source, $"copy_{Guid.NewGuid():N}", targetConnectionId: Guid.NewGuid().ToString());

            Assert.Equal("Failed", Status(finished));
            Assert.Equal("NotConnected", finished.GetProperty("errorCode").GetString());
        }

        // ---- Stop ----

        [Fact]
        public async Task Stop_cancels_a_running_copy_and_leaves_no_table()
        {
            await using var env = await NewEnvAsync();
            var source = await BigTableAsync(env);
            var target = $"copy_{Guid.NewGuid():N}";
            var copyId = Guid.NewGuid().ToString();
            await env.PostCopyAsync(copyId, source, target).ShouldBeAsync(HttpStatusCode.Accepted);

            var moving = await env.Hub.WaitForCopyProgressAsync(copyId, p => p.GetProperty("rowsCopied").GetInt64() > 0, TimeSpan.FromSeconds(15));
            Assert.NotNull(moving);
            Assert.True(moving.Value.GetProperty("estimatedRows").GetInt64() > 0);

            await env.Session.Client.PostAsync($"/api/tableCopy/cancel/{copyId}", content: null).ShouldBeAsync(HttpStatusCode.NoContent);

            var finished = await env.Hub.WaitForCopyFinishedAsync(copyId, StopTimeout);
            Assert.Equal("Cancelled", Status(finished));
            await env.RowsAsync(target).ShouldBeAsync(HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task Disconnecting_the_target_connection_stops_the_copy()
        {
            await using var env = await NewEnvAsync();
            var source = await BigTableAsync(env);
            var second = await env.ConnectAgainAsync();
            var copyId = Guid.NewGuid().ToString();
            await env.PostCopyAsync(copyId, source, $"copy_{Guid.NewGuid():N}", targetConnectionId: second).ShouldBeAsync(HttpStatusCode.Accepted);
            var moving = await env.Hub.WaitForCopyProgressAsync(copyId, p => p.GetProperty("rowsCopied").GetInt64() > 0, TimeSpan.FromSeconds(15));
            Assert.NotNull(moving);

            await env.Session.Client.PostAsync($"/api/databaseConnection/disconnect/{second}", content: null).ShouldBeAsync(HttpStatusCode.OK);

            var finished = await env.Hub.WaitForCopyFinishedAsync(copyId, StopTimeout);
            Assert.Equal("Cancelled", Status(finished));
        }
    }

    // The demo's database user can't create tables, and its guests are refused here instead of counting a violation each.
    [Collection(DemoCollection.Name)]
    public class TableCopyGuestTests
    {
        private readonly DemoAppFixture _fixture;

        public TableCopyGuestTests(DemoAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_guest_is_refused_by_both_endpoints()
        {
            using var guest = await _fixture.NewGuestAsync();
            var id = Guid.NewGuid().ToString();

            var response = await guest.Client.PostAsJsonAsync("/api/tableCopy", new
            {
                copyId = id,
                sourceConnectionId = id,
                sourceDatabase = "postgres",
                sourceSchema = "public",
                sourceTable = "t",
                targetConnectionId = id,
                targetDatabase = "postgres",
                targetSchema = "public",
                targetTable = "u",
                mode = "Create"
            }).ShouldBeAsync(HttpStatusCode.Forbidden);
            Assert.Equal("Not available in the demo.", await response.ErrorMessageAsync());
            await guest.Client.PostAsync($"/api/tableCopy/cancel/{id}", content: null).ShouldBeAsync(HttpStatusCode.Forbidden);
        }

        [Fact]
        public async Task A_guest_cannot_convert_an_object()
        {
            using var guest = await _fixture.NewGuestAsync();
            var id = Guid.NewGuid().ToString();
            var place = new ConversionCalls.Place(id, "postgres", "public", "v");

            foreach (var route in new[] { "check", "convert", "create" })
            {
                var response = await guest.Client.PostAsJsonAsync($"/api/objectConversion/{route}", ConversionCalls.CreateBody(place, "View", "CREATE VIEW v AS SELECT 1"))
                    .ShouldBeAsync(HttpStatusCode.Forbidden);
                Assert.Equal("Not available in the demo.", await response.ErrorMessageAsync());
            }
        }
    }
}
