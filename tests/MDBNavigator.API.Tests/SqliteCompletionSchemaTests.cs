using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Workbench.Application.Schema;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The names for autocomplete over HTTP. What it reads and leaves out is in the provider's own SqliteCompletionTests, which need no API.
    [Collection(SqliteCollection.Name)]
    public class SqliteCompletionSchemaTests
    {
        private readonly SqliteAppFixture _fixture;

        public SqliteCompletionSchemaTests(SqliteAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task The_names_are_the_files_tables_and_views_with_their_columns()
        {
            using var client = await _fixture.NewUserAsync();
            var id = await SqliteAppFixture.ConnectAsync(client);

            var completion = await (await client.GetAsync($"/api/databaseSchema/completion/{id}?database={SqliteAppFixture.Database}")
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal("shop.db", completion.GetProperty("databaseName").GetString());
            Assert.Equal("""["main"]""", completion.GetProperty("searchPath").GetRawText());
            Assert.Equal("""["main"]""", completion.GetProperty("schemas").GetRawText());
            Assert.Equal("[]", completion.GetProperty("functions").GetRawText());
            Assert.False(completion.GetProperty("caseSensitive").GetBoolean());
            Assert.False(completion.GetProperty("truncated").GetBoolean());
            Assert.False(completion.TryGetProperty("columnsMissingForNow", out _));
            // What only the assistant needs to know.
            Assert.DoesNotContain("columnsUnknown", completion.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("notForAssistant", completion.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(
                ["table customer(id INTEGER, email varchar(200), note )", "view customer_view(id INTEGER, email varchar(200))",
                    "table order line(order_id INT, line INT, customer_id INT, price numeric(10,2))"],
                completion.GetProperty("relations").EnumerateArray().Select(relation => $"{relation.GetProperty("kind").GetString()} {relation.GetProperty("name").GetString()}("
                    + string.Join(", ", relation.GetProperty("columns").EnumerateArray().Select(c => $"{c.GetProperty("name").GetString()} {c.GetProperty("dataType").GetString()}")) + ")"));
        }

        // The other types' answers never have the field.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void That_columns_are_missing_for_now_is_only_in_the_answer_when_they_are(bool isMissing)
        {
            var answer = new CompletionSchemaDto
            {
                ConnectionId = "a", DataSource = "SQLite", DatabaseName = "a.db", SearchPath = [], Schemas = [], Relations = [], Functions = [], CaseSensitive = false, Truncated = false, ColumnsMissingForNow = isMissing
            };

            Assert.Equal(isMissing, JsonSerializer.SerializeToElement(answer, JsonSerializerOptions.Web).TryGetProperty("columnsMissingForNow", out _));
        }
    }
}
