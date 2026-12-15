using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The Edit Data endpoints, against the test container's PostgreSQL. Each fact signs in a fresh user and creates its
    // own table (edit_<guid>) through a query run, so facts share no data.
    [Collection(ApiCollection.Name)]
    public class TableDataTests
    {
        // Every kind of column the editor treats differently: a key, a length-limited text, NULLable text, numeric and
        // bigint (must stay exact), a default, jsonb, a generated column, an identity column and bytea.
        private const string StandardTable = """
            create table @T (id int primary key, name varchar(5) not null, note text, amount numeric(10,2), big bigint,
                made timestamptz default now(), doc jsonb, total int generated always as (id * 2) stored,
                n int generated always as identity, data bytea);
            insert into @T (id, name, note, amount, big, doc) values
                (3, 'three', '', 0.5, 3, null),
                (1, 'one', null, 12.50, 9223372036854775807, '{"a": 1}'),
                (2, 'two', 'line1' || chr(10) || 'line2', 3, 5, null);
            """;

        // The columns of StandardTable, by position.
        private const int Id = 0, Name = 1, Note = 2, Amount = 3, Big = 4, Made = 5, Doc = 6, Total = 7, Data = 9;

        private readonly AppFixture _fixture;

        public TableDataTests(AppFixture fixture) => _fixture = fixture;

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

            // Creates a table named edit_<guid> from a script that writes @T for it.
            public async Task<string> NewTableAsync(string script = StandardTable)
            {
                var table = $"edit_{Guid.NewGuid():N}";
                await RunAsync(script.Replace("@T", table));
                return table;
            }

            public Task<HttpResponseMessage> RowsAsync(string table, string? filter = null, string schema = "public")
                => Session.Client.PostAsJsonAsync($"/api/tableData/rows/{ConnectionId}", new { database = AppFixture.Database, schema, table, filter });

            public Task<HttpResponseMessage> ScriptAsync(string table, object[] changes, string schema = "public")
                => Session.Client.PostAsJsonAsync($"/api/tableData/script/{ConnectionId}", new { database = AppFixture.Database, schema, table, changes });

            public Task<HttpResponseMessage> ApplyAsync(string table, object[] changes, string schema = "public")
                => Session.Client.PostAsJsonAsync($"/api/tableData/apply/{ConnectionId}", new { database = AppFixture.Database, schema, table, changes });

            // The rows as text, one array per row.
            public async Task<string?[][]> ValuesAsync(string table, string? filter = null, string schema = "public")
            {
                var body = await (await RowsAsync(table, filter, schema).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                return ValuesOf(body);
            }
        }

        private async Task<Env> NewEnvAsync()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            var connectionId = await session.ConnectAsync();
            return new Env(session, connectionId, await session.ListenAsync());
        }

        private static string?[][] ValuesOf(JsonElement body)
            => body.GetProperty("rows").EnumerateArray()
                .Select(row => row.GetProperty("values").EnumerateArray()
                    .Select(v => v.ValueKind == JsonValueKind.Null ? null : v.GetString()).ToArray())
                .ToArray();

        private static object Cell(string column, string? value, string? original = null) => new { column, value, original };

        private static object Update(string[] key, params object[] cells) => new { kind = "Update", key, cells };

        private static object Insert(params object[] cells) => new { kind = "Insert", key = (string[]?)null, cells };

        private static object Delete(string[] key) => new { kind = "Delete", key, cells = Array.Empty<object>() };

        private static string Join(IEnumerable<string?> values) => string.Join("|", values.Select(v => v ?? "<null>"));

        // ---- Rows ----

        [Fact]
        public async Task Rows_describes_the_columns_and_returns_every_value_as_exact_text()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            var body = await (await env.RowsAsync(table).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.False(body.GetProperty("hasMore").GetBoolean());
            Assert.Equal(table, body.GetProperty("table").GetString());
            var columns = body.GetProperty("columns").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!);
            Assert.Equal(10, columns.Count);

            Assert.Equal(1, columns["id"].GetProperty("keyPosition").GetInt32());
            Assert.Equal(JsonValueKind.Null, columns["name"].GetProperty("keyPosition").ValueKind);
            Assert.Equal("Number", columns["id"].GetProperty("category").GetString());
            Assert.Equal("Text", columns["name"].GetProperty("category").GetString());
            Assert.Equal("character varying(5)", columns["name"].GetProperty("dataTypeName").GetString());
            Assert.Equal("Number", columns["amount"].GetProperty("category").GetString());
            Assert.Equal("Number", columns["big"].GetProperty("category").GetString());
            Assert.Equal("DateTime", columns["made"].GetProperty("category").GetString());
            Assert.Equal("Json", columns["doc"].GetProperty("category").GetString());
            Assert.Equal("Binary", columns["data"].GetProperty("category").GetString());

            Assert.False(columns["id"].GetProperty("isNullable").GetBoolean());
            Assert.False(columns["name"].GetProperty("isNullable").GetBoolean());
            Assert.True(columns["note"].GetProperty("isNullable").GetBoolean());

            Assert.Equal("Generated", columns["total"].GetProperty("readOnly").GetString());
            Assert.Equal("Identity", columns["n"].GetProperty("readOnly").GetString());
            Assert.Equal("Binary", columns["data"].GetProperty("readOnly").GetString());
            Assert.Equal(JsonValueKind.Null, columns["note"].GetProperty("readOnly").ValueKind);

            // A default, a generated and an identity column are not NULL when an INSERT leaves them out.
            Assert.True(columns["made"].GetProperty("hasDefault").GetBoolean());
            Assert.True(columns["total"].GetProperty("hasDefault").GetBoolean());
            Assert.True(columns["n"].GetProperty("hasDefault").GetBoolean());
            Assert.False(columns["note"].GetProperty("hasDefault").GetBoolean());

            var rows = ValuesOf(body);
            Assert.Equal(3, rows.Length);
            // Order by the key although the rows were inserted as 3, 1, 2.
            Assert.Equal(new[] { "1", "2", "3" }, rows.Select(r => r[Id]));
            Assert.Equal("9223372036854775807", rows[0][Big]);
            Assert.Equal("12.50", rows[0][Amount]);
            Assert.Equal("""{"a": 1}""", rows[0][Doc]);
            Assert.Null(rows[0][Note]);
            Assert.Equal("", rows[2][Note]);
            Assert.Equal("line1\nline2", rows[1][Note]);
            Assert.Equal("2", rows[0][Total]);
            Assert.Null(rows[0][Data]);
            Assert.NotNull(rows[0][Made]);
        }

        [Fact]
        public async Task A_filter_narrows_the_rows()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            var rows = await env.ValuesAsync(table, "id > 1");

            Assert.Equal(new[] { "2", "3" }, rows.Select(r => r[Id]));
        }

        [Fact]
        public async Task A_filter_ending_in_a_comment_still_closes()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            var rows = await env.ValuesAsync(table, "id = 2 -- only the second");

            Assert.Equal(new[] { "2" }, rows.Select(r => r[Id]));
        }

        [Fact]
        public async Task A_filter_of_more_than_one_statement_is_refused()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            var response = await env.RowsAsync(table, $"id > 1; drop table {table}").ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("one condition", await response.ErrorMessageAsync());
            Assert.Equal(3, (await env.ValuesAsync(table)).Length);
        }

        [Fact]
        public async Task A_filter_with_a_syntax_error_answers_with_the_servers_message()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            var response = await env.RowsAsync(table, "id >> > 1").ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("syntax error", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_filter_can_not_write_because_the_load_is_read_only()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            var response = await env.RowsAsync(table, $"id = (select 1 from (select nextval('{table}_n_seq')) s)").ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("read-only transaction", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_filter_over_the_limit_is_refused()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            await env.RowsAsync(table, new string('x', 4001)).ShouldBeAsync(HttpStatusCode.BadRequest);
        }

        [Fact]
        public async Task More_than_a_thousand_rows_come_back_as_a_thousand_and_hasMore()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("""
                create table @T (id int primary key, v text);
                insert into @T select g, 'short' from generate_series(1, 1001) g;
                """);

            var body = await (await env.RowsAsync(table).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(1000, body.GetProperty("rows").GetArrayLength());
            Assert.True(body.GetProperty("hasMore").GetBoolean());
            Assert.Equal("1000", ValuesOf(body)[^1][0]);
        }

        [Fact]
        public async Task A_value_longer_than_ten_thousand_characters_is_cut_and_marked()
        {
            await using var env = await NewEnvAsync();
            // Characters outside the BMP count as one each, as PostgreSQL counts them.
            var table = await env.NewTableAsync("""
                create table @T (id int primary key, v text, w text);
                insert into @T values (1, repeat('x', 20000), 'ok'), (2, repeat(chr(128512), 10000), 'ok'), (3, repeat(chr(128512), 10001), 'ok');
                """);

            var body = await (await env.RowsAsync(table).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            var rows = body.GetProperty("rows").EnumerateArray().ToArray();
            Assert.Equal(10_000, rows[0].GetProperty("values")[1].GetString()!.Length);
            Assert.Equal(new[] { 1 }, rows[0].GetProperty("cut").EnumerateArray().Select(c => c.GetInt32()));
            // Exactly the limit is not cut (20,000 UTF-16 units, 10,000 characters).
            Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("cut").ValueKind);
            Assert.Equal(20_000, rows[1].GetProperty("values")[1].GetString()!.Length);
            // One over is, and the cut keeps whole characters (surrogate pairs).
            Assert.Equal(new[] { 1 }, rows[2].GetProperty("cut").EnumerateArray().Select(c => c.GetInt32()));
            Assert.Equal(20_000, rows[2].GetProperty("values")[1].GetString()!.Length);
        }

        [Fact]
        public async Task A_table_without_a_primary_key_is_read_only()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("create table @T (a int, b text); insert into @T values (1, 'x');");

            var body = await (await env.RowsAsync(table).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(body.GetProperty("hasPrimaryKey").GetBoolean());
            Assert.Single(body.GetProperty("rows").EnumerateArray());

            var response = await env.ApplyAsync(table, [Insert(Cell("a", "2"))]).ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("no primary key", await response.ErrorMessageAsync());
            await env.ScriptAsync(table, [Insert(Cell("a", "2"))]).ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Single(await env.ValuesAsync(table));
        }

        [Fact]
        public async Task An_unknown_table_or_a_view_is_not_found()
        {
            await using var env = await NewEnvAsync();

            await env.RowsAsync("no_such_table_" + Guid.NewGuid().ToString("N")).ShouldBeAsync(HttpStatusCode.NotFound);
            await env.RowsAsync("smoke_items_view").ShouldBeAsync(HttpStatusCode.NotFound);
            await env.ApplyAsync("smoke_items_view", [Insert(Cell("id", "9"))]).ShouldBeAsync(HttpStatusCode.NotFound);
            await env.ScriptAsync("smoke_items_view", [Insert(Cell("id", "9"))]).ShouldBeAsync(HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task An_unknown_connection_is_refused_by_every_endpoint()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var unknown = Guid.NewGuid().ToString();
            var changes = new[] { Insert(Cell("id", "9")) };

            await session.Client.PostAsJsonAsync($"/api/tableData/rows/{unknown}", new { database = AppFixture.Database, schema = "public", table = "smoke_items" })
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            await session.Client.PostAsJsonAsync($"/api/tableData/script/{unknown}", new { database = AppFixture.Database, schema = "public", table = "smoke_items", changes })
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            await session.Client.PostAsJsonAsync($"/api/tableData/apply/{unknown}", new { database = AppFixture.Database, schema = "public", table = "smoke_items", changes })
                .ShouldBeAsync(HttpStatusCode.BadRequest);
        }

        // ---- Script ----

        [Fact]
        public async Task The_script_lists_deletes_then_updates_then_inserts_and_does_what_apply_does()
        {
            await using var env = await NewEnvAsync();
            var applied = await env.NewTableAsync();
            var scripted = await env.NewTableAsync();
            // Given in another order than they run in. Values with a quote, a backslash, a line break and NULL.
            object[] ChangesFor() =>
            [
                Insert(Cell("id", "10"), Cell("name", "ten"), Cell("note", "it's a\\b\nc"), Cell("big", "7"), Cell("doc", """{"k": [1, 2]}"""), Cell("amount", null)),
                Update(["1"], Cell("name", "uno", "one"), Cell("note", "x", null)),
                Delete(["3"]),
            ];

            var scriptResponse = await env.ScriptAsync(scripted, ChangesFor()).ShouldBeAsync(HttpStatusCode.OK);
            var script = (await scriptResponse.JsonAsync()).GetProperty("script").GetString()!;

            Assert.Contains("begin;", script);
            Assert.Contains("commit;", script);
            var delete = script.IndexOf("delete from", StringComparison.Ordinal);
            var update = script.IndexOf("update", StringComparison.Ordinal);
            var insert = script.IndexOf("insert into", StringComparison.Ordinal);
            Assert.True(delete >= 0 && delete < update && update < insert, script);
            Assert.Contains("E'it''s a\\\\b\nc'", script);

            // The script on one table does what apply does on the other (the made column is now(): left out).
            await env.RunAsync(script);
            var applyResponse = await env.ApplyAsync(applied, ChangesFor()).ShouldBeAsync(HttpStatusCode.OK);
            Assert.True((await applyResponse.JsonAsync()).GetProperty("applied").GetBoolean());

            string[] Flatten(string?[][] rows) => rows.Select(r => Join(r.Where((_, i) => i != Made))).ToArray();
            var expected = Flatten(await env.ValuesAsync(applied));
            Assert.Equal(3, expected.Length);
            Assert.Equal(expected, Flatten(await env.ValuesAsync(scripted)));
        }

        // ---- Apply ----

        [Fact]
        public async Task Apply_changes_a_cell_and_the_reload_shows_it()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            var response = await env.ApplyAsync(table, [Update(["1"], Cell("name", "uno", "one"))]).ShouldBeAsync(HttpStatusCode.OK);

            var body = await response.JsonAsync();
            Assert.True(body.GetProperty("applied").GetBoolean());
            Assert.Equal(1, body.GetProperty("rowsAffected").GetInt32());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("failedChange").ValueKind);
            Assert.Equal(JsonValueKind.Null, body.GetProperty("error").ValueKind);
            Assert.Equal("uno", (await env.ValuesAsync(table))[0][Name]);
        }

        [Fact]
        public async Task Apply_keeps_exact_values_and_tells_NULL_from_an_empty_string()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            var response = await env.ApplyAsync(table,
            [
                Update(["1"], Cell("big", "9223372036854775806", "9223372036854775807"), Cell("note", "", null), Cell("amount", "123.456", "12.50")),
                Update(["3"], Cell("note", null, "")),
            ]).ShouldBeAsync(HttpStatusCode.OK);

            Assert.True((await response.JsonAsync()).GetProperty("applied").GetBoolean());
            var rows = await env.ValuesAsync(table);
            Assert.Equal("9223372036854775806", rows[0][Big]);
            Assert.Equal("", rows[0][Note]);
            // numeric(10,2): the column's modifier is applied by the assignment, as for any insert.
            Assert.Equal("123.46", rows[0][Amount]);
            Assert.Null(rows[2][Note]);
        }

        [Fact]
        public async Task A_stale_original_stops_the_apply_and_writes_nothing()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();
            // Someone else changes row 1 after it was loaded.
            await env.RunAsync($"update {table} set name = 'eins' where id = 1");

            var response = await env.ApplyAsync(table,
            [
                Update(["2"], Cell("name", "zwei", "two")),
                Update(["1"], Cell("name", "uno", "one")),
                Insert(Cell("id", "20"), Cell("name", "twenty")),
            ]).ShouldBeAsync(HttpStatusCode.OK);

            var body = await response.JsonAsync();
            Assert.False(body.GetProperty("applied").GetBoolean());
            Assert.Equal(0, body.GetProperty("rowsAffected").GetInt32());
            Assert.Equal(1, body.GetProperty("failedChange").GetInt32());
            Assert.Contains("changed or deleted since it was loaded", body.GetProperty("error").GetString());
            var rows = await env.ValuesAsync(table);
            Assert.Equal(new[] { "eins", "two", "three" }, rows.Select(r => r[Name]));
        }

        [Fact]
        public async Task A_row_deleted_by_someone_else_stops_an_update_and_a_delete()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();
            await env.RunAsync($"delete from {table} where id in (1, 2)");

            var update = await (await env.ApplyAsync(table, [Update(["1"], Cell("name", "uno", "one"))]).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var delete = await (await env.ApplyAsync(table, [Delete(["2"])]).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(update.GetProperty("applied").GetBoolean());
            Assert.False(delete.GetProperty("applied").GetBoolean());
            Assert.Equal(0, delete.GetProperty("failedChange").GetInt32());
        }

        [Theory]
        [InlineData("id", "abc", "invalid input syntax for type integer")]
        [InlineData("name", "abcdef", "value too long")]
        [InlineData("name", null, "null value in column")]
        public async Task A_value_the_database_refuses_fails_that_change_and_writes_nothing(string column, string? value, string message)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();
            // The first change is fine; the second is refused, so the first must not stay.
            var refused = column == "id" ? Insert(Cell("id", value), Cell("name", "x")) : Update(["1"], Cell(column, value, "one"));

            var response = await env.ApplyAsync(table, [Update(["2"], Cell("name", "zwei", "two")), refused]).ShouldBeAsync(HttpStatusCode.OK);

            var body = await response.JsonAsync();
            Assert.False(body.GetProperty("applied").GetBoolean());
            Assert.Equal(1, body.GetProperty("failedChange").GetInt32());
            Assert.Contains(message, body.GetProperty("error").GetString());
            var rows = await env.ValuesAsync(table);
            Assert.Equal(new[] { "one", "two", "three" }, rows.Select(r => r[Name]));
        }

        // A deferred constraint is checked at commit, for all changes at once: the apply answers without a change index,
        // and the deferral itself is kept (a row may point to one added after it in the same apply).
        [Fact]
        public async Task A_deferred_constraint_that_fails_at_commit_writes_nothing_and_names_no_change()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("create table @T (id int primary key, parent int references @T (id) deferrable initially deferred, name text); insert into @T values (1, null, 'one');");

            var response = await env.ApplyAsync(table, [Update(["1"], Cell("name", "uno", "one")), Insert(Cell("id", "2"), Cell("parent", "99"))]).ShouldBeAsync(HttpStatusCode.OK);

            var body = await response.JsonAsync();
            Assert.False(body.GetProperty("applied").GetBoolean());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("failedChange").ValueKind);
            Assert.Contains("foreign key constraint", body.GetProperty("error").GetString());
            Assert.Equal(new[] { "1", null, "one" }, Assert.Single(await env.ValuesAsync(table)));

            var forward = await (await env.ApplyAsync(table, [Insert(Cell("id", "3"), Cell("parent", "4")), Insert(Cell("id", "4"))]).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.True(forward.GetProperty("applied").GetBoolean());
        }

        // The server ends the connection while it commits: nobody can tell from outside whether the commit was done.
        [Fact]
        public async Task A_connection_lost_during_the_commit_is_not_reported_as_nothing_saved()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync(EndConnection + "create table @T (id int primary key, name text); create constraint trigger t after insert on @T deferrable initially deferred for each row execute function @T_end();");

            var response = await env.ApplyAsync(table, [Insert(Cell("id", "1"))]).ShouldBeAsync(HttpStatusCode.OK);

            var body = await response.JsonAsync();
            Assert.False(body.GetProperty("applied").GetBoolean());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("failedChange").ValueKind);
            Assert.True(body.GetProperty("mayBeSaved").GetBoolean());
        }

        // Before the commit it is certain that nothing was saved, also when there is no connection left to roll back on.
        [Fact]
        public async Task A_connection_lost_during_a_change_names_the_change_and_saves_nothing()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync(EndConnection + "create table @T (id int primary key, name text); create trigger t after insert on @T for each row when (new.id = 2) execute function @T_end();");

            var response = await env.ApplyAsync(table, [Insert(Cell("id", "1")), Insert(Cell("id", "2"))]).ShouldBeAsync(HttpStatusCode.OK);

            var body = await response.JsonAsync();
            Assert.False(body.GetProperty("applied").GetBoolean());
            Assert.Equal(1, body.GetProperty("failedChange").GetInt32());
            Assert.False(body.GetProperty("mayBeSaved").GetBoolean());
            Assert.Empty(await env.ValuesAsync(table));
        }

        private const string EndConnection = "create function @T_end() returns trigger language plpgsql as 'begin perform pg_terminate_backend(pg_backend_pid()); return null; end'; ";

        // format_type names char(n) and bit(n) just "character" and "bit", which a cast reads as one character or bit.
        [Fact]
        public async Task Fixed_length_char_and_bit_columns_keep_the_whole_value()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("create table @T (id int primary key, c char(3), b bit(3), ca char(3)[]); insert into @T values (1, 'abc', B'000', '{abc}');");

            var response = await env.ApplyAsync(table, [Update(["1"], Cell("c", "xyz", "abc"), Cell("b", "101", "000"), Cell("ca", "{abc,def}", "{abc}"))]).ShouldBeAsync(HttpStatusCode.OK);

            Assert.True((await response.JsonAsync()).GetProperty("applied").GetBoolean());
            Assert.Equal(new[] { "1", "xyz", "101", "{abc,def}" }, Assert.Single(await env.ValuesAsync(table)));
            // Too long is an error, not a silent cut.
            var tooLong = await (await env.ApplyAsync(table, [Update(["1"], Cell("c", "wxyz", "xyz"))]).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.False(tooLong.GetProperty("applied").GetBoolean());
            Assert.Contains("value too long", tooLong.GetProperty("error").GetString());
        }

        [Fact]
        public async Task An_insert_without_cells_gets_the_defaults_and_a_duplicate_key_fails()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync("create table @T (id int primary key default 7, name text default 'dflt', made timestamptz default now());");

            var first = await (await env.ApplyAsync(table, [Insert()]).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var second = await (await env.ApplyAsync(table, [Insert()]).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(first.GetProperty("applied").GetBoolean());
            var row = Assert.Single(await env.ValuesAsync(table));
            Assert.Equal(new[] { "7", "dflt" }, row.Take(2));
            Assert.NotNull(row[2]);
            Assert.False(second.GetProperty("applied").GetBoolean());
            Assert.Equal(0, second.GetProperty("failedChange").GetInt32());
            Assert.Contains("duplicate key value", second.GetProperty("error").GetString());
        }

        [Fact]
        public async Task Deleting_a_row_and_adding_one_with_the_same_key_works()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            // The insert is listed first, but deletes run first.
            var response = await env.ApplyAsync(table, [Insert(Cell("id", "1"), Cell("name", "again")), Delete(["1"])]).ShouldBeAsync(HttpStatusCode.OK);

            Assert.True((await response.JsonAsync()).GetProperty("applied").GetBoolean());
            Assert.Equal("again", (await env.ValuesAsync(table))[0][Name]);
        }

        [Fact]
        public async Task The_primary_key_value_itself_can_be_changed()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            var response = await env.ApplyAsync(table, [Update(["1"], Cell("id", "11", "1"))]).ShouldBeAsync(HttpStatusCode.OK);

            Assert.True((await response.JsonAsync()).GetProperty("applied").GetBoolean());
            Assert.Equal(new[] { "2", "3", "11" }, (await env.ValuesAsync(table)).Select(r => r[Id]));
        }

        [Fact]
        public async Task Names_that_need_quoting_work()
        {
            await using var env = await NewEnvAsync();
            var schema = $"Edit \"Q\" {Guid.NewGuid():N}";
            var quoted = "\"" + schema.Replace("\"", "\"\"") + "\"";
            await env.RunAsync($"""
                create schema {quoted};
                create table {quoted}."Mixed Case" ("Order Id" int primary key, "Note" text);
                insert into {quoted}."Mixed Case" values (1, 'before');
                """);

            var response = await env.ApplyAsync("Mixed Case", [Update(["1"], Cell("Note", "after", "before"))], schema).ShouldBeAsync(HttpStatusCode.OK);

            Assert.True((await response.JsonAsync()).GetProperty("applied").GetBoolean());
            Assert.Equal(new[] { "1", "after" }, Assert.Single(await env.ValuesAsync("Mixed Case", schema: schema)));
            var script = (await (await env.ScriptAsync("Mixed Case", [Update(["1"], Cell("Note", "x", "after"))], schema).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync())
                .GetProperty("script").GetString()!;
            Assert.Contains("\"Mixed Case\"", script);
            Assert.Contains("\"Order Id\" = '1'", script);
        }

        // ---- Requests that can't be done as asked ----

        [Theory]
        [InlineData("total")]
        [InlineData("n")]
        [InlineData("data")]
        public async Task A_read_only_column_can_not_be_changed(string column)
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            var update = await env.ApplyAsync(table, [Update(["1"], Cell(column, "5"))]).ShouldBeAsync(HttpStatusCode.BadRequest);
            var insert = await env.ScriptAsync(table, [Insert(Cell("id", "9"), Cell(column, "5"))]).ShouldBeAsync(HttpStatusCode.BadRequest);

            var updateMessage = await update.ErrorMessageAsync();
            Assert.Contains("can't be changed", updateMessage);
            Assert.Contains("Change 1:", updateMessage);
            Assert.Contains($"\"{column}\"", await insert.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_request_that_does_not_fit_the_table_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            async Task AssertRefusedAsync(string expected, params object[] changes)
            {
                var response = await env.ApplyAsync(table, changes).ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.Contains(expected, await response.ErrorMessageAsync());
            }

            await AssertRefusedAsync("the key has 2 values, the table's key has 1", Update(["1", "2"], Cell("name", "x")));
            await AssertRefusedAsync("the key has 0 values", Delete([]));
            await AssertRefusedAsync("a key is only for updates and deletes", new { kind = "Insert", key = new[] { "1" }, cells = new[] { Cell("name", "x") } });
            await AssertRefusedAsync("needs the row's key", new { kind = "Update", key = (string[]?)null, cells = new[] { Cell("name", "x") } });
            await AssertRefusedAsync("the column \"nope\" does not exist", Insert(Cell("nope", "x")));
            await AssertRefusedAsync("the column \"name\" appears twice", Update(["1"], Cell("name", "x"), Cell("name", "y")));
            await AssertRefusedAsync("an update must change at least one column", Update(["1"]));
            await AssertRefusedAsync("a delete has no column values", new { kind = "Delete", key = new[] { "1" }, cells = new[] { Cell("name", "x") } });
            await AssertRefusedAsync("Change 2:", Insert(Cell("id", "9"), Cell("name", "x")), Delete([]));
            await AssertRefusedAsync("There are no changes");

            Assert.Equal(3, (await env.ValuesAsync(table)).Length);
        }

        [Fact]
        public async Task More_than_a_thousand_changes_are_refused()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();
            var changes = Enumerable.Range(0, 1001).Select(_ => Delete(["1"])).ToArray();

            var response = await env.ApplyAsync(table, changes).ShouldBeAsync(HttpStatusCode.BadRequest);
            await env.ScriptAsync(table, changes).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("At most 1000", await response.ErrorMessageAsync());
            Assert.Equal(3, (await env.ValuesAsync(table)).Length);
        }

        [Fact]
        public async Task An_unknown_kind_or_a_missing_table_name_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();
            var table = await env.NewTableAsync();

            await env.ApplyAsync(table, [new { kind = "Upsert", key = new[] { "1" }, cells = Array.Empty<object>() }]).ShouldBeAsync(HttpStatusCode.BadRequest);
            await env.Session.Client.PostAsJsonAsync($"/api/tableData/rows/{env.ConnectionId}", new { database = AppFixture.Database, schema = "public", table = "" })
                .ShouldBeAsync(HttpStatusCode.BadRequest);
        }
    }

    // The demo's database user can't write, and its guests are refused here instead of counting a violation each.
    [Collection(DemoCollection.Name)]
    public class TableDataGuestTests
    {
        private readonly DemoAppFixture _fixture;

        public TableDataGuestTests(DemoAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_guest_is_refused_by_every_endpoint()
        {
            using var guest = await _fixture.NewGuestAsync();
            var id = Guid.NewGuid().ToString();
            var changes = new[] { new { kind = "Delete", key = new[] { "1" }, cells = Array.Empty<object>() } };

            var response = await guest.Client.PostAsJsonAsync($"/api/tableData/rows/{id}", new { database = "postgres", schema = "public", table = "t" })
                .ShouldBeAsync(HttpStatusCode.Forbidden);
            Assert.Equal("Not available in the demo.", await response.ErrorMessageAsync());
            await guest.Client.PostAsJsonAsync($"/api/tableData/script/{id}", new { database = "postgres", schema = "public", table = "t", changes })
                .ShouldBeAsync(HttpStatusCode.Forbidden);
            await guest.Client.PostAsJsonAsync($"/api/tableData/apply/{id}", new { database = "postgres", schema = "public", table = "t", changes })
                .ShouldBeAsync(HttpStatusCode.Forbidden);
        }
    }
}
