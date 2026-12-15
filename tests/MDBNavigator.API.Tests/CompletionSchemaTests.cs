using MDBNavigator.API.Tests.Infrastructure;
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

        private async Task<JsonElement> GetCompletionAsync()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            var response = await session.Client.GetAsync($"/api/databaseSchema/completion/{connectionId}?database=postgres").ShouldBeAsync(HttpStatusCode.OK);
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
