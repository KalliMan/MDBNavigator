using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Text;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Importing a CSV file into a SQLite file, through the API. What becomes of each value, locks, limits and Stop are in the provider's unit tests
    // (SqliteTableImporterTests); here are the lines of the messages, the answers' status codes, and a large upload that fails early.
    [Collection(SqliteCollection.Name)]
    public sealed class SqliteCsvImportTests : IAsyncLifetime
    {
        private const string Database = "shop.db";

        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("mdbnav-tests-sqlite-import-");
        private readonly SqliteAppFixture _readOnly;
        private ApiFactory _factory = null!;
        private HttpClient _client = null!;
        private string _connectionId = "";

        public SqliteCsvImportTests(SqliteAppFixture readOnly) => _readOnly = readOnly;

        private string File => Path.Combine(_folder.FullName, Database);

        public async Task InitializeAsync()
        {
            SqliteAppFixture.CreateDatabase(File, "create table item(id integer primary key, name text not null, price real); insert into item values (1, 'one', 5);");
            _factory = new ApiFactory(new Dictionary<string, string> { ["Sqlite:Folder"] = _folder.FullName, ["Sqlite:AllowWrites"] = "true" });
            _client = await SqliteAppFixture.NewUserAsync(_factory);
            _connectionId = await SqliteAppFixture.ConnectAsync(_client);
        }

        public async Task DisposeAsync()
        {
            _client.Dispose();
            await _factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            System.IO.File.Delete(_factory.AppDbPath);
            _folder.Delete(recursive: true);
        }

        private static MultipartFormDataContent Upload(object options, string csv) => new()
        {
            { new StringContent(JsonSerializer.Serialize(options), Encoding.UTF8, "application/json"), "options" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "data.csv" }
        };

        // columns: "id:Integer" for a new table, "id" for an existing one, in the file's order.
        private static object Target(string table, bool emptyAsNull, params string[] columns) => new
        {
            database = Database, schema = "main", table, mode = columns[0].Contains(':') ? "Create" : "Append", delimiter = "Comma", hasHeader = true, emptyAsNull,
            columns = columns.Select((column, i) => new { source = i, name = column.Split(':')[0], type = column.Split(':').ElementAtOrDefault(1) }), sampleIsWholeFile = true
        };

        private Task<HttpResponseMessage> PostAsync(string action, object target, string csv) => _client.PostAsync($"/api/csvImport/{action}/{_connectionId}", Upload(target, csv));

        private async Task<(bool Imported, long Rows, string? Error, long? Line, bool IsUnknown)> ImportAsync(object target, string csv)
        {
            var body = await (await PostAsync("import", target, csv).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            return (body.GetProperty("imported").GetBoolean(), body.GetProperty("rowsImported").GetInt64(), body.GetProperty("error").GetString(),
                body.GetProperty("line").ValueKind == JsonValueKind.Null ? null : body.GetProperty("line").GetInt64(), body.GetProperty("outcomeUnknown").GetBoolean());
        }

        private string Dump(string sql)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = File, Pooling = false }.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar()?.ToString() ?? "";
        }

        [Fact]
        public async Task Import_is_offered_only_where_the_files_may_be_changed()
        {
            using var reader = await SqliteAppFixture.NewUserAsync(_readOnly.Factory);
            var id = await SqliteAppFixture.ConnectAsync(reader);
            foreach (var action in (string[])["script", "import"])
            {
                var refused = await reader.PostAsync($"/api/csvImport/{action}/{id}", Upload(Target("n", true, "a:Text"), "a\n1\n")).ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.Equal("Not available for SQLite.", await refused.ErrorMessageAsync());
            }
        }

        // What the dialog reads off to offer text for a column of numbers.
        [Fact]
        public async Task The_preview_says_which_numbers_a_double_keeps()
        {
            var preview = await (await _client.PostAsync("/api/csvImport/preview",
                Upload(new { fileName = "a.csv", hasHeader = true, sampleIsWholeFile = true }, "a,b,c,d\n1.5,0.12345678901234567890,x,+49301234567\n")).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal(["Numeric True", "Numeric False", "Text ", "BigInt False"],
                preview.GetProperty("columns").EnumerateArray().Select(column => $"{column.GetProperty("type").GetString()} {column.GetProperty("isSafeNumber")}"));
        }

        [Fact]
        public async Task A_new_table_and_an_existing_one()
        {
            const string csv = "id,when,ok,amount\n1,2024-01-31,true,1.50\n2,,no,\n";
            var target = Target("sales", true, "id:Integer", "when:Text", "ok:Boolean", "amount:Numeric");
            var script = await (await PostAsync("script", target, csv).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Contains("    (1, '2024-01-31', 1, 1.5),\n    (2, NULL, 0, NULL);", script.GetProperty("script").GetString());
            Assert.Equal("1", Dump("select count(*) from sqlite_schema"));

            Assert.Equal((true, 2, null, null, false), await ImportAsync(target, csv));
            Assert.Equal("1 '2024-01-31' 1 1.5, 2 NULL 0 NULL", Dump("select group_concat(id || ' ' || quote(\"when\") || ' ' || ok || ' ' || quote(amount), ', ') from sales"));

            Assert.Equal((true, 1, null, null, false), await ImportAsync(Target("item", false, "name", "price"), "name,price\n,7\n"));
            Assert.Equal("1 'one' 5.0, 2 '' 7.0", Dump("select group_concat(id || ' ' || quote(name) || ' ' || quote(price), ', ') from item"));

            // A name of 128 characters, and one more.
            Assert.True((await ImportAsync(Target(new string('t', 128), true, "a:Text"), "a\n1\n")).Imported);
            await PostAsync("import", Target(new string('t', 129), true, "a:Text"), "a\n1\n").ShouldBeAsync(HttpStatusCode.BadRequest);
        }

        [Fact]
        public async Task A_refused_file_leaves_nothing_and_names_the_line()
        {
            // The first record has a line break in it.
            Assert.Equal((false, 0, "Line 5, column n: it isn't a number. Choose text for the column to keep its values as they are. The value is \"x\".", 5L, false),
                await ImportAsync(Target("n", true, "a:Text", "n:Integer"), "a,n\n\"1\n2\",1\nb,2\nc,x\n"));
            Assert.Equal((false, 0, "Line 3: Error 1555: UNIQUE constraint failed: item.id", 3L, false), await ImportAsync(Target("item", true, "id", "name"), "id,name\n2,two\n1,again\n"));
            var wrongWidth = await ImportAsync(Target("n", true, "a:Text", "b:Text"), "a,b\n1,2\n3\n");
            Assert.Equal((false, 3L), (wrongWidth.Imported, wrongWidth.Line));
            Assert.Equal("1 1", Dump("select (select count(*) from sqlite_schema) || ' ' || (select count(*) from item)"));

            var taken = await PostAsync("import", Target("ITEM", true, "a:Text"), "a\n1\n").ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal("The table can't be made: table \"ITEM\" already exists. Choose another name.", await taken.ErrorMessageAsync());
            await PostAsync("import", Target("nosuch", true, "a"), "a\n1\n").ShouldBeAsync(HttpStatusCode.NotFound);

            using var other = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = File, Pooling = false }.ConnectionString);
            other.Open();
            SqliteAppFixture.Run(other, "begin immediate; insert into item values (9, 'nine', 9)");
            var locked = await PostAsync("import", Target("n", true, "a:Text"), "a\n1\n").ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal("Error 5: database is locked\nHINT: Another program or user is reading or changing this file. Try again in a moment.", await locked.ErrorMessageAsync());
            Assert.Equal([Database, Database + "-journal"], _folder.EnumerateFiles().Select(file => file.Name).Order());
        }

        // The answer arrives although most of the file wasn't read when the row failed.
        [Fact]
        public async Task An_error_early_in_a_large_file()
        {
            var csv = new StringBuilder("n\nx\n").Insert(4, "1\n", 5_000_000).ToString();
            var answer = await ImportAsync(Target("n", true, "n:Integer"), csv);
            Assert.Equal((false, 2L), (answer.Imported, answer.Line));
            Assert.Equal("1", Dump("select count(*) from sqlite_schema"));
        }
    }
}
