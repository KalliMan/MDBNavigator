using MDBNavigator.API.Tests.Infrastructure;
using Npgsql;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The sample objects come from AppFixture's SampleSchema.
    [Collection(ApiCollection.Name)]
    public class CompletionSchemaTests
    {
        private readonly AppFixture _fixture;

        public CompletionSchemaTests(AppFixture fixture) => _fixture = fixture;

        private async Task<JsonElement> GetCompletionAsync(string database = AppFixture.Database)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            var response = await session.Client.GetAsync($"/api/databaseSchema/completion/{connectionId}?database={database}").ShouldBeAsync(HttpStatusCode.OK);
            return await response.JsonAsync();
        }

        private static JsonElement Relation(JsonElement completion, string schema, string name)
            => completion.GetProperty("relations").EnumerateArray().Single(relation =>
                relation.GetProperty("schema").GetString() == schema && relation.GetProperty("name").GetString() == name);

        [Fact]
        public async Task Completion_lists_a_table_with_its_columns_in_order()
        {
            var completion = await GetCompletionAsync();

            var table = Relation(completion, "public", "smoke_items");
            Assert.Equal("table", table.GetProperty("kind").GetString());
            var columns = table.GetProperty("columns");
            Assert.Equal(["id", "name", "note"], columns.Strings("name"));
            Assert.Equal(["integer", "character varying(50)", "text"], columns.Strings("dataType"));
        }

        [Fact]
        public async Task Completion_lists_a_view_as_a_view()
        {
            var completion = await GetCompletionAsync();

            Assert.Equal("view", Relation(completion, "public", "smoke_items_view").GetProperty("kind").GetString());
        }

        [Fact]
        public async Task Completion_keeps_names_with_quotes_and_capitals_as_they_are()
        {
            var completion = await GetCompletionAsync();

            Assert.Contains("Smoke \"Quoted\"", completion.GetProperty("schemas").EnumerateArray().Select(schema => schema.GetString()));
            var table = Relation(completion, "Smoke \"Quoted\"", "Mixed Case");
            Assert.Equal(["Order Id", "Note"], table.GetProperty("columns").Strings("name"));
        }

        [Fact]
        public async Task Completion_lists_functions_and_procedures_once_per_name()
        {
            var completion = await GetCompletionAsync();

            var functions = completion.GetProperty("functions").EnumerateArray().ToList();
            // smoke_add has two overloads in the sample schema, and still shows once.
            var add = Assert.Single(functions, function => function.GetProperty("name").GetString() == "smoke_add");
            Assert.Equal("function", add.GetProperty("kind").GetString());
            var noop = Assert.Single(functions, function => function.GetProperty("name").GetString() == "smoke_noop");
            Assert.Equal("procedure", noop.GetProperty("kind").GetString());
        }

        [Fact]
        public async Task Completion_has_the_search_path_and_leaves_system_schemas_out()
        {
            var completion = await GetCompletionAsync();

            Assert.Contains("public", completion.GetProperty("searchPath").EnumerateArray().Select(schema => schema.GetString()));
            Assert.DoesNotContain("pg_catalog", completion.GetProperty("schemas").EnumerateArray().Select(schema => schema.GetString()));
            Assert.False(completion.GetProperty("truncated").GetBoolean());
        }

        // The caps cut the end of the lists, so the order decides which names are lost: the other schemas' first.
        [Fact]
        public async Task The_search_paths_schemas_come_first()
        {
            var database = $"completion_{Guid.NewGuid():N}";
            await ExecuteAsync(AppFixture.Database, $"create database {database}");
            await ExecuteAsync(database, $"alter database {database} set search_path = sales, public");
            await ExecuteAsync(database, """
                create schema archive;
                create schema sales;
                create table archive.film (archive_id int, title text);
                create table public.film (public_id int, title text);
                create table sales.film (sales_id int, title text);
                create function archive.rate(a int) returns int language sql as 'select 1';
                create function public.rate(a int) returns int language sql as 'select 1';
                create function public.rate(a text) returns int language sql as 'select 1';
                create procedure sales.rate() language sql as 'select 1';
                """);

            var completion = await GetCompletionAsync(database);

            string[] order = ["sales", "public", "archive"];
            Assert.Equal(["sales", "public"], completion.GetProperty("searchPath").EnumerateArray().Select(schema => schema.GetString()));
            Assert.Equal(order, completion.GetProperty("relations").Strings("schema"));
            Assert.Equal(order, completion.GetProperty("functions").Strings("schema"));
            Assert.Equal(["public_id", "title"], Relation(completion, "public", "film").GetProperty("columns").Strings("name"));
        }

        // In a database of the test's own, past the app: a run in the app only reaches the sample database.
        private async Task ExecuteAsync(string database, string sql)
        {
            await using var connection = new NpgsqlConnection(
                $"Host={_fixture.PgHost};Port={_fixture.PgPort};Username={AppFixture.PgUser};Password={AppFixture.PgPassword};Database={database};Pooling=false");
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        [Fact]
        public async Task Completion_says_that_case_tells_names_apart()
        {
            var completion = await GetCompletionAsync();

            Assert.True(completion.GetProperty("caseSensitive").GetBoolean());
        }

        [Fact]
        public async Task Completion_for_an_unknown_connection_is_a_bad_request()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            await session.Client.GetAsync($"/api/databaseSchema/completion/{Guid.NewGuid()}?database=postgres").ShouldBeAsync(HttpStatusCode.BadRequest);
        }
    }
}
