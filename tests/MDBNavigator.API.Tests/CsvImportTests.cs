using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The Import CSV endpoints (2.7), against the test container's PostgreSQL. Each fact signs in a fresh user and works in
    // a schema of its own (csv_<guid>), so facts share no data.
    [Collection(ApiCollection.Name)]
    public class CsvImportTests
    {
        private readonly AppFixture _fixture;

        public CsvImportTests(AppFixture fixture) => _fixture = fixture;

        // ---- Helpers ----

        private sealed record Env(ApiSession Session, string ConnectionId, HubListener Hub, string Schema) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                await Hub.DisposeAsync();
                Session.Dispose();
            }

            public async Task RunAsync(string sql)
            {
                var run = await Session.RunAsync(ConnectionId, sql, Hub);
                Assert.True(run.Finished.GetProperty("status").GetString() == "Completed", $"Setup failed: {run.Finished.GetProperty("error")}");
            }

            public string NewTable() => $"imp_{Guid.NewGuid():N}";

            public Task<HttpResponseMessage> PreviewAsync(byte[] file, string fileName = "data.csv", string? delimiter = null, bool hasHeader = true,
                bool sampleIsWholeFile = true)
                => Session.Client.PostAsync("/api/csvImport/preview",
                    Upload(new { fileName, delimiter, hasHeader, sampleIsWholeFile }, file));

            public Task<HttpResponseMessage> ScriptAsync(object options, byte[] file)
                => Session.Client.PostAsync($"/api/csvImport/script/{ConnectionId}", Upload(options, file));

            public Task<HttpResponseMessage> ImportAsync(object options, byte[] file)
                => Session.Client.PostAsync($"/api/csvImport/import/{ConnectionId}", Upload(options, file));

            // The options of a script or import, in the shape the dialog sends.
            public object Options(string mode, string table, object[] columns, bool emptyAsNull = true, bool hasHeader = true, string delimiter = "Comma")
                => new
                {
                    database = AppFixture.Database,
                    schema = Schema,
                    table,
                    mode,
                    delimiter,
                    hasHeader,
                    emptyAsNull,
                    columns,
                    sampleIsWholeFile = true
                };

            // The table's rows as text, ordered by the first column (a number). Null when a value is NULL.
            public async Task<string?[][]> ValuesAsync(string table)
            {
                var response = await Session.Client.PostAsJsonAsync($"/api/tableData/rows/{ConnectionId}",
                    new { database = AppFixture.Database, schema = Schema, table })
                    .ShouldBeAsync(HttpStatusCode.OK);
                var body = await response.JsonAsync();
                return body.GetProperty("rows").EnumerateArray()
                    .Select(row => row.GetProperty("values").EnumerateArray()
                        .Select(v => v.ValueKind == JsonValueKind.Null ? null : v.GetString()).ToArray())
                    .OrderBy(values => long.Parse(values[0]!))
                    .ToArray();
            }
        }

        private async Task<Env> NewEnvAsync()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            var connectionId = await session.ConnectAsync();
            var env = new Env(session, connectionId, await session.ListenAsync(), $"csv_{Guid.NewGuid():N}");
            await env.RunAsync($"create schema {env.Schema};");
            return env;
        }

        // The upload the browser sends: the options part first, then the file part.
        private static MultipartFormDataContent Upload(object options, byte[] file)
            => new()
            {
                { new StringContent(JsonSerializer.Serialize(options), Encoding.UTF8, "application/json"), "options" },
                { new ByteArrayContent(file), "file", "data.csv" }
            };

        private static void Same(string?[] expected, string?[] actual)
            => Assert.Equal((IReadOnlyList<string?>)expected, actual);

        private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

        private static object Column(int source, string name, string? type = null) => new { source, name, type };

        // ---- Preview ----

        [Fact]
        public async Task Preview_detects_the_delimiter_and_suggests_names_and_types()
        {
            await using var env = await NewEnvAsync();
            var file = Text("Order ID;Name;Name;;Amount;Day;Paid;Zip\n"
                + "1;Ann;X;;10.5;2024-01-31;true;01234\n"
                + "2;Bob;Y;;3;2024-02-01;false;00123\n"
                + "3;Cy;Z;;7.25;2024-02-02;yes;98765\n");

            var body = await (await env.PreviewAsync(file, "Sales Report 2024.csv").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal("Semicolon", body.GetProperty("delimiter").GetString());
            Assert.True(body.GetProperty("hasHeader").GetBoolean());
            Assert.Equal("sales_report_2024", body.GetProperty("suggestedTableName").GetString());
            Assert.Equal(3, body.GetProperty("rowCount").GetInt32());
            Assert.False(body.GetProperty("sampleCut").GetBoolean());

            var columns = body.GetProperty("columns");
            Assert.Equal(["order_id", "name", "name_2", "column_4", "amount", "day", "paid", "zip"], columns.Strings("name"));
            Assert.Equal(["Integer", "Text", "Text", "Text", "Numeric", "Date", "Boolean", "Text"], columns.Strings("type"));
            Assert.Equal("Order ID", columns[0].GetProperty("header").GetString());
            Assert.Equal(JsonValueKind.Null, columns[3].GetProperty("header").ValueKind);
            Assert.Equal("01234", columns[7].GetProperty("sample").GetString());

            var rows = body.GetProperty("rows");
            Assert.Equal(3, rows.GetArrayLength());
            Same(["2", "Bob", "Y", "", "3", "2024-02-01", "false", "00123"], rows[1].EnumerateArray().Select(v => v.GetString()).ToArray());
        }

        [Fact]
        public async Task Preview_of_a_cut_sample_says_so_and_drops_the_interrupted_record()
        {
            await using var env = await NewEnvAsync();

            var body = await (await env.PreviewAsync(Text("a,b\n1,2\n3,"), sampleIsWholeFile: false).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(body.GetProperty("sampleCut").GetBoolean());
            Assert.Equal(1, body.GetProperty("rowCount").GetInt32());
        }

        [Fact]
        public async Task Preview_of_a_row_with_the_wrong_number_of_values_names_the_line()
        {
            await using var env = await NewEnvAsync();

            var response = await env.PreviewAsync(Text("a,b,c\n1,2,3\n4,5\n")).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Line 3 has 2 values; the first line has 3.", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task Preview_of_bytes_that_are_not_UTF8_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();

            var response = await env.PreviewAsync([0x61, 0x2C, 0xC3, 0x28, 0x0A]).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("The file is not UTF-8 text. Save it as UTF-8 (in Excel: CSV UTF-8) and try again.", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task Preview_of_an_empty_file_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();

            var response = await env.PreviewAsync([]).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("The file is empty.", await response.ErrorMessageAsync());
        }

        // ---- Upload shape ----

        [Fact]
        public async Task An_upload_without_the_options_part_first_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();
            var form = new MultipartFormDataContent { { new ByteArrayContent(Text("a,b\n1,2\n")), "file", "data.csv" } };

            var response = await env.Session.Client.PostAsync("/api/csvImport/preview", form).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("The first part must be \"options\".", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task An_upload_without_the_file_part_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();
            var form = new MultipartFormDataContent { { new StringContent("{}", Encoding.UTF8, "application/json"), "options" } };

            var response = await env.Session.Client.PostAsync("/api/csvImport/preview", form).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("The second part must be \"file\".", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_request_that_is_not_multipart_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();

            var response = await env.Session.Client.PostAsJsonAsync("/api/csvImport/preview", new { hasHeader = true }).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("The request must be multipart/form-data with an options part and then a file part.", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task Options_that_are_not_JSON_are_a_bad_request()
        {
            await using var env = await NewEnvAsync();
            var form = new MultipartFormDataContent
            {
                { new StringContent("{ not json", Encoding.UTF8, "application/json"), "options" },
                { new ByteArrayContent(Text("a\n1\n")), "file", "data.csv" }
            };

            var response = await env.Session.Client.PostAsync("/api/csvImport/preview", form).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("The options part is not valid JSON.", await response.ErrorMessageAsync());
        }

        // ---- Script ----

        [Fact]
        public async Task Script_for_a_new_table_shows_the_create_and_the_inserts()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            var options = env.Options("Create", table, [Column(0, "id", "Integer"), Column(1, "name", "Text")]);

            var body = await (await env.ScriptAsync(options, Text("id,name\n1,Ann\n2,\n")).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(string.Join("\n",
                $"-- Import into \"{env.Schema}\".\"{table}\": 2 rows.",
                "begin;",
                "",
                $"create table \"{env.Schema}\".\"{table}\" (",
                "    \"id\" integer,",
                "    \"name\" text",
                ");",
                "",
                $"insert into \"{env.Schema}\".\"{table}\" (\"id\", \"name\") values",
                "    ('1', 'Ann'),",
                "    ('2', NULL);",
                "",
                "commit;"), body.GetProperty("script").GetString());
            Assert.Equal(2, body.GetProperty("rowsInScript").GetInt32());
            Assert.False(body.GetProperty("moreRows").GetBoolean());
        }

        [Fact]
        public async Task Script_of_a_file_with_more_than_1000_rows_holds_the_first_1000()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            var options = env.Options("Create", table, [Column(0, "id", "Integer")]);
            var file = Text("id\n" + string.Concat(Enumerable.Range(1, 1500).Select(i => i + "\n")));

            var body = await (await env.ScriptAsync(options, file).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(1000, body.GetProperty("rowsInScript").GetInt32());
            Assert.True(body.GetProperty("moreRows").GetBoolean());
            Assert.StartsWith($"-- Import into \"{env.Schema}\".\"{table}\": the first 1,000 rows of the file. Import sends every row, with COPY.\nbegin;",
                body.GetProperty("script").GetString());
        }

        [Fact]
        public async Task Script_for_a_new_table_that_exists_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            await env.RunAsync($"create table {env.Schema}.{table} (id int);");

            var response = await env.ScriptAsync(env.Options("Create", table, [Column(0, "id", "Integer")]), Text("id\n1\n"))
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("already exists", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task Script_for_a_new_table_in_a_missing_schema_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();
            var options = new
            {
                database = AppFixture.Database,
                schema = $"nope_{Guid.NewGuid():N}",
                table = "t",
                mode = "Create",
                delimiter = "Comma",
                hasHeader = true,
                emptyAsNull = true,
                columns = new[] { Column(0, "id", "Integer") },
                sampleIsWholeFile = true
            };

            var response = await env.ScriptAsync(options, Text("id\n1\n")).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("does not exist", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task Script_for_a_new_table_without_a_type_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();

            var response = await env.ScriptAsync(env.Options("Create", env.NewTable(), [Column(0, "id")]), Text("id\n1\n"))
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("Column id needs a type.", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task Script_for_an_existing_table_refuses_an_unknown_column_a_generated_column_and_a_missing_table()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            await env.RunAsync($"create table {env.Schema}.{table} (id int, total int generated always as (id * 2) stored);");
            var file = Text("a,b\n1,2\n");

            var unknown = await env.ScriptAsync(env.Options("Append", table, [Column(0, "id"), Column(1, "nope")]), file)
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal($"Table {env.Schema}.{table} has no column named nope.", await unknown.ErrorMessageAsync());

            var generated = await env.ScriptAsync(env.Options("Append", table, [Column(0, "id"), Column(1, "total")]), file)
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal("Column total is generated, so its values can't be imported.", await generated.ErrorMessageAsync());

            await env.ScriptAsync(env.Options("Append", env.NewTable(), [Column(0, "id")]), file).ShouldBeAsync(HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task Script_for_an_existing_table_with_an_identity_column_moves_its_sequence()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            await env.RunAsync($"create table {env.Schema}.{table} (id int generated always as identity, name text);");

            var body = await (await env.ScriptAsync(env.Options("Append", table, [Column(0, "id"), Column(1, "name")]), Text("id,name\n1,Ann\n"))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            var script = body.GetProperty("script").GetString()!;
            Assert.Contains("overriding system value values", script);
            Assert.Contains("pg_catalog.setval", script);
            Assert.DoesNotContain("create table", script);
        }

        // ---- Import ----

        [Fact]
        public async Task Import_into_a_new_table_writes_every_value_exactly()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            var options = env.Options("Create", table, [Column(0, "id", "Integer"), Column(1, "text", "Text")]);
            var file = Text("id,text\n1,\"say \"\"hi\"\"\"\n2,\"line1\nline2\"\n3,C:\\temp\\x\\n\n4,\n");

            var body = await (await env.ImportAsync(options, file).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(body.GetProperty("imported").GetBoolean());
            Assert.Equal(4, body.GetProperty("rowsImported").GetInt64());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("error").ValueKind);

            var rows = await env.ValuesAsync(table);
            Same(["1", "say \"hi\""], rows[0]);
            Same(["2", "line1\nline2"], rows[1]);
            Same(["3", "C:\\temp\\x\\n"], rows[2]);
            Same(["4", null], rows[3]);
        }

        [Fact]
        public async Task Import_of_a_file_bigger_than_the_buffers_writes_every_row()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            var options = env.Options("Create", table, [Column(0, "id", "Integer"), Column(1, "name", "Text")]);
            // About 4 MB: many 64 KB blocks on the way in (the reader's) and out (the COPY writer's).
            var file = Text("id,name\n" + string.Concat(Enumerable.Range(1, 200_000).Select(i => $"{i},\"name, number {i}\"\n")));

            var body = await (await env.ImportAsync(options, file).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(body.GetProperty("imported").GetBoolean());
            Assert.Equal(200_000, body.GetProperty("rowsImported").GetInt64());
            var last = await (await env.Session.Client.PostAsJsonAsync($"/api/tableData/rows/{env.ConnectionId}",
                new { database = AppFixture.Database, schema = env.Schema, table, filter = "id > 199999" }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var values = last.GetProperty("rows")[0].GetProperty("values").EnumerateArray().Select(v => v.GetString()).ToArray();
            Same(["200000", "name, number 200000"], values);
        }

        [Fact]
        public async Task Import_keeps_empty_values_as_empty_text_when_asked()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            var options = env.Options("Create", table, [Column(0, "id", "Integer"), Column(1, "v", "Text")], emptyAsNull: false);

            await env.ImportAsync(options, Text("id,v\n1,\n2,x\n")).ShouldBeAsync(HttpStatusCode.OK);

            var rows = await env.ValuesAsync(table);
            Same(["1", ""], rows[0]);
            Same(["2", "x"], rows[1]);
        }

        [Fact]
        public async Task Import_converts_the_chosen_types_in_the_database()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            var options = env.Options("Create", table,
                [Column(0, "id", "BigInt"), Column(1, "price", "Numeric"), Column(2, "day", "Date"), Column(3, "ok", "Boolean"), Column(4, "doc", "Jsonb")]);

            var body = await (await env.ImportAsync(options, Text("id,price,day,ok,doc\n9000000000,12.50,2024-01-31,yes,\"{\"\"a\"\": 1}\"\n"))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(body.GetProperty("imported").GetBoolean());
            var rows = await env.ValuesAsync(table);
            Same(["9000000000", "12.50", "2024-01-31", "true", "{\"a\": 1}"], rows[0]);
        }

        [Fact]
        public async Task Import_of_a_file_with_only_a_header_makes_an_empty_table()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();

            var body = await (await env.ImportAsync(env.Options("Create", table, [Column(0, "id", "Integer")]), Text("id\n"))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(body.GetProperty("imported").GetBoolean());
            Assert.Equal(0, body.GetProperty("rowsImported").GetInt64());
            Assert.Empty(await env.ValuesAsync(table));
        }

        [Fact]
        public async Task Import_into_an_existing_table_with_an_identity_column_moves_the_sequence()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            await env.RunAsync($"create table {env.Schema}.{table} (id integer generated by default as identity, name text, note text default 'dflt');");

            // The file's columns are in another order, and "note" is left out, so it gets its default.
            var options = env.Options("Append", table, [Column(1, "id"), Column(0, "name")]);
            var body = await (await env.ImportAsync(options, Text("name,id\nAnn,1\nBob,2\nCy,3\n")).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.True(body.GetProperty("imported").GetBoolean());
            Assert.Equal(3, body.GetProperty("rowsImported").GetInt64());

            await env.RunAsync($"insert into {env.Schema}.{table} default values;");

            var rows = await env.ValuesAsync(table);
            Same(["1", "Ann", "dflt"], rows[0]);
            Same(["3", "Cy", "dflt"], rows[2]);
            Assert.Equal("4", rows[3][0]);
        }

        [Fact]
        public async Task Import_writes_values_into_a_GENERATED_ALWAYS_identity_column()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            await env.RunAsync($"create table {env.Schema}.{table} (id integer generated always as identity, name text);");

            var body = await (await env.ImportAsync(env.Options("Append", table, [Column(0, "id"), Column(1, "name")]), Text("id,name\n7,Ann\n8,Bob\n"))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(body.GetProperty("imported").GetBoolean());
            await env.RunAsync($"insert into {env.Schema}.{table} (name) values ('next');");
            var rows = await env.ValuesAsync(table);
            Same(["7", "Ann"], rows[0]);
            Same(["9", "next"], rows[2]);
        }

        [Fact]
        public async Task Import_into_a_table_that_exists_or_is_missing_is_refused_before_any_row()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            await env.RunAsync($"create table {env.Schema}.{table} (id int);");
            var file = Text("id\n1\n");

            var exists = await env.ImportAsync(env.Options("Create", table, [Column(0, "id", "Integer")]), file).ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("already exists", await exists.ErrorMessageAsync());

            await env.ImportAsync(env.Options("Append", env.NewTable(), [Column(0, "id")]), file).ShouldBeAsync(HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task A_value_the_database_refuses_names_its_file_line_and_leaves_no_table()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            var options = env.Options("Create", table, [Column(0, "id", "Integer"), Column(1, "note", "Text")]);
            // Data row 1 is on lines 2 and 3 (a quoted line break), so data row 2 is on line 4.
            var file = Text("id,note\n1,\"a\nb\"\nabc,x\n");

            var body = await (await env.ImportAsync(options, file).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(body.GetProperty("imported").GetBoolean());
            Assert.Equal(0, body.GetProperty("rowsImported").GetInt64());
            Assert.Equal(4, body.GetProperty("line").GetInt64());
            // One line number only: the file line and the column, without COPY's own "COPY t, line 2" (the data row).
            var error = body.GetProperty("error").GetString();
            Assert.StartsWith("Line 4, column id: 22P02: ", error);
            Assert.DoesNotContain("CONTEXT", error);

            // The table was part of the transaction: it can be created again.
            await env.ScriptAsync(options, file).ShouldBeAsync(HttpStatusCode.OK);
        }

        [Fact]
        public async Task A_row_with_the_wrong_number_of_values_names_its_line_and_leaves_no_table()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            var options = env.Options("Create", table, [Column(0, "a", "Integer"), Column(1, "b", "Integer")]);
            var file = Text("a,b\n1,2\n3\n4,5\n");

            var body = await (await env.ImportAsync(options, file).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(body.GetProperty("imported").GetBoolean());
            Assert.Equal(3, body.GetProperty("line").GetInt64());
            Assert.Equal("Line 3 has 1 values; the first line has 2.", body.GetProperty("error").GetString());

            // The table was part of the transaction: the name is free again.
            await env.ScriptAsync(options, Text("a,b\n1,2\n")).ShouldBeAsync(HttpStatusCode.OK);
        }

        [Fact]
        public async Task A_failed_append_writes_nothing()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            await env.RunAsync($"create table {env.Schema}.{table} (id integer);");

            var body = await (await env.ImportAsync(env.Options("Append", table, [Column(0, "id")]), Text("id\n1\n2\nx\n"))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(body.GetProperty("imported").GetBoolean());
            Assert.Equal(4, body.GetProperty("line").GetInt64());
            Assert.Empty(await env.ValuesAsync(table));
        }

        [Fact]
        public async Task Import_of_a_file_that_is_not_UTF8_is_an_answer_not_an_error()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();

            var body = await (await env.ImportAsync(env.Options("Create", table, [Column(0, "a", "Text")]), [0x61, 0x0A, 0xC3, 0x28, 0x0A])
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(body.GetProperty("imported").GetBoolean());
            Assert.Contains("is not UTF-8 text", body.GetProperty("error").GetString());
        }

        [Fact]
        public async Task Import_options_that_break_a_rule_are_a_bad_request()
        {
            await using var env = await NewEnvAsync();
            var file = Text("a,b\n1,2\n");

            var twice = await env.ImportAsync(env.Options("Create", env.NewTable(), [Column(0, "x", "Text"), Column(1, "x", "Text")]), file)
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("Column x is named twice.", await twice.ErrorMessageAsync());

            var none = await env.ImportAsync(env.Options("Create", env.NewTable(), []), file).ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("Choose at least one column to import.", await none.ErrorMessageAsync());

            var beyond = await env.ImportAsync(env.Options("Create", env.NewTable(), [Column(5, "x", "Text")]), file).ShouldBeAsync(HttpStatusCode.OK);
            Assert.Equal("The file has 2 columns, but column 6 was chosen.", (await beyond.JsonAsync()).GetProperty("error").GetString());

            var longName = await env.ImportAsync(env.Options("Create", new string('t', 64), [Column(0, "x", "Text")]), file)
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("The table name can be at most 63 characters.", await longName.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_column_name_over_PostgreSQLs_limit_is_a_bad_request_not_cut()
        {
            await using var env = await NewEnvAsync();

            var response = await env.ImportAsync(env.Options("Create", env.NewTable(), [Column(0, new string('c', 64), "Text")]), Text("a\n1\n"))
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("is longer than PostgreSQL's limit of 63 bytes.", await response.ErrorMessageAsync());
        }

        // The browser does that by itself when its connection drops before the answer (RunOnceAttribute).
        [Fact]
        public async Task A_request_that_is_sent_twice_imports_once()
        {
            await using var env = await NewEnvAsync();
            var table = env.NewTable();
            await env.RunAsync($"create table {env.Schema}.{table} (id int);");
            var key = Guid.NewGuid().ToString();

            for (var time = 0; time < 2; time++)
            {
                var request = new HttpRequestMessage(HttpMethod.Post, $"/api/csvImport/import/{env.ConnectionId}")
                {
                    Content = Upload(env.Options("Append", table, [Column(0, "id")]), Text("id\n1\n2\n"))
                };
                request.Headers.Add("Idempotency-Key", key);
                var answer = await (await env.Session.Client.SendAsync(request).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.Equal(2, answer.GetProperty("rowsImported").GetInt64());
            }

            Assert.Equal(2, (await env.ValuesAsync(table)).Length);
        }

        // The server ends the connection while it commits: nobody can tell from outside whether the commit was done.
        [Fact]
        public async Task A_connection_lost_during_the_commit_is_not_reported_as_nothing_written()
        {
            await using var env = await NewEnvAsync();
            var (table, options) = await EndingAsync(env, "create constraint trigger t after insert on @T deferrable initially deferred for each row execute function @T_end();");

            var answer = await (await env.ImportAsync(options, Text("id\n1\n2\n")).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(answer.GetProperty("imported").GetBoolean());
            Assert.True(answer.GetProperty("outcomeUnknown").GetBoolean());
            Assert.EndsWith($"so it isn't known whether they are there. Look at {env.Schema}.{table} before you import again: either all 2 rows were added, or none.",
                answer.GetProperty("error").GetString());
        }

        // One row is not "all 1 rows".
        [Fact]
        public async Task The_unknown_outcome_of_one_row_is_told_in_the_singular()
        {
            await using var env = await NewEnvAsync();
            var (table, options) = await EndingAsync(env, "create constraint trigger t after insert on @T deferrable initially deferred for each row execute function @T_end();");

            var answer = await (await env.ImportAsync(options, Text("id\n1\n")).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.True(answer.GetProperty("outcomeUnknown").GetBoolean());
            Assert.EndsWith($"Look at {env.Schema}.{table} before you import again: either the row was added, or it wasn't.", answer.GetProperty("error").GetString());
        }

        [Fact]
        public async Task A_connection_lost_before_the_commit_writes_nothing()
        {
            await using var env = await NewEnvAsync();
            var (table, options) = await EndingAsync(env, "create trigger t after insert on @T for each row when (new.id = 2) execute function @T_end();");

            var answer = await (await env.ImportAsync(options, Text("id\n1\n2\n")).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(answer.GetProperty("imported").GetBoolean());
            Assert.False(answer.GetProperty("outcomeUnknown").GetBoolean());
            Assert.Empty(await env.ValuesAsync(table));
        }

        // A table whose trigger ends the connection.
        private static async Task<(string Table, object Options)> EndingAsync(Env env, string trigger)
        {
            var table = env.NewTable();
            await env.RunAsync($"create table @T (id int); create function @T_end() returns trigger language plpgsql as 'begin perform pg_terminate_backend(pg_backend_pid()); return null; end'; {trigger}"
                .Replace("@T", $"{env.Schema}.{table}"));
            return (table, env.Options("Append", table, [Column(0, "id")]));
        }

        [Fact]
        public async Task Import_without_a_connection_is_a_bad_request()
        {
            await using var env = await NewEnvAsync();
            var options = env.Options("Create", env.NewTable(), [Column(0, "a", "Text")]);

            await env.Session.Client.PostAsync($"/api/csvImport/import/{Guid.NewGuid()}", Upload(options, Text("a\n1\n")))
                .ShouldBeAsync(HttpStatusCode.BadRequest);
        }
    }

    // The demo's database user can't write: guests get the preview and the script, and the import is refused before any of
    // the file is read.
    [Collection(DemoCollection.Name)]
    public class CsvImportGuestTests
    {
        private readonly DemoAppFixture _fixture;

        public CsvImportGuestTests(DemoAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_guest_may_preview_and_get_the_script_but_not_import()
        {
            using var guest = await _fixture.NewGuestAsync();
            var connection = await (await guest.Client.PostAsync("/api/demo/connect", null).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var connectionId = connection.GetProperty("connectionId").GetString();
            var database = connection.GetProperty("databaseName").GetString();
            var file = Encoding.UTF8.GetBytes("id,name\n1,Ann\n");

            MultipartFormDataContent Upload(object options) => new()
            {
                { new StringContent(JsonSerializer.Serialize(options), Encoding.UTF8, "application/json"), "options" },
                { new ByteArrayContent(file), "file", "data.csv" }
            };
            var importOptions = new
            {
                database,
                schema = "public",
                table = "guest_import",
                mode = "Create",
                delimiter = "Comma",
                hasHeader = true,
                emptyAsNull = true,
                columns = new[] { new { source = 0, name = "id", type = "Integer" }, new { source = 1, name = "name", type = "Text" } },
                sampleIsWholeFile = true
            };

            await guest.Client.PostAsync("/api/csvImport/preview", Upload(new { fileName = "data.csv", hasHeader = true, sampleIsWholeFile = true }))
                .ShouldBeAsync(HttpStatusCode.OK);

            var script = await (await guest.Client.PostAsync($"/api/csvImport/script/{connectionId}", Upload(importOptions))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.StartsWith("-- Import into \"public\".\"guest_import\"", script.GetProperty("script").GetString());

            var refused = await guest.Client.PostAsync($"/api/csvImport/import/{connectionId}", Upload(importOptions))
                .ShouldBeAsync(HttpStatusCode.Forbidden);
            Assert.Equal("Not available in the demo.", await refused.ErrorMessageAsync());
        }
    }
}
