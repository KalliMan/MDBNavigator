using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // MySQL's and MariaDB's side of CompletionSchemaTests; mirrors SqlServerCompletionSchemaTests. The sample objects come from
    // MySqlServerFixture. Written once, run against both servers; where they differ, the expected values pick by IsMariaDb.
    public abstract class MySqlCompletionSchemaTests
    {
        private readonly MySqlServerFixture _fixture;

        protected MySqlCompletionSchemaTests(MySqlServerFixture fixture) => _fixture = fixture;

        protected async Task<JsonElement> GetCompletionAsync(object? connectBody = null)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, connectBody);
            var response = await session.Client.GetAsync($"/api/databaseSchema/completion/{connectionId}?database={MySqlServerFixture.Database}")
                .ShouldBeAsync(HttpStatusCode.OK);
            return await response.JsonAsync();
        }

        private static List<string?> Texts(JsonElement completion, string list)
            => completion.GetProperty(list).EnumerateArray().Select(item => item.GetString()).ToList();

        protected static List<string?> RelationNames(JsonElement completion)
            => completion.GetProperty("relations").EnumerateArray().Select(relation => relation.GetProperty("name").GetString()).ToList();

        protected static JsonElement Relation(JsonElement completion, string name)
            => completion.GetProperty("relations").EnumerateArray().Single(relation => relation.GetProperty("name").GetString() == name);

        [Fact]
        public async Task Completion_lists_a_table_with_its_columns_in_order_and_their_types()
        {
            var completion = await GetCompletionAsync();

            var table = Relation(completion, "smoke_items");
            Assert.Equal("smoke", table.GetProperty("schema").GetString());
            Assert.Equal("table", table.GetProperty("kind").GetString());
            var columns = table.GetProperty("columns");
            Assert.Equal(["id", "name", "note"], columns.Strings("name"));
            // MariaDB still writes the display width MySQL 8 dropped.
            Assert.Equal([_fixture.IsMariaDb ? "int(11)" : "int", "varchar(50)", "text"], columns.Strings("dataType"));
        }

        [Fact]
        public async Task Completion_lists_a_view_as_a_view()
        {
            var completion = await GetCompletionAsync();

            var view = Relation(completion, "smoke_items_view");
            Assert.Equal("view", view.GetProperty("kind").GetString());
            Assert.Equal(["id", "name"], view.GetProperty("columns").Strings("name"));
        }

        [Fact]
        public async Task Completion_keeps_names_with_backticks_quotes_and_capitals_as_they_are()
        {
            var completion = await GetCompletionAsync();

            var table = Relation(completion, "Mixed `Case`");
            Assert.Equal(["Order Id", "No\"te"], table.GetProperty("columns").Strings("name"));
        }

        [Fact]
        public async Task Completion_lists_the_functions_and_the_procedures()
        {
            var completion = await GetCompletionAsync();

            var functions = completion.GetProperty("functions").EnumerateArray()
                .ToDictionary(function => function.GetProperty("name").GetString()!, function => function.GetProperty("kind").GetString());
            Assert.Equal("function", functions["smoke_add"]);
            Assert.Equal("procedure", functions["smoke_noop"]);
            Assert.All(completion.GetProperty("functions").EnumerateArray(), function => Assert.Equal("smoke", function.GetProperty("schema").GetString()));
        }

        // A database is MySQL's schema: only the connected one, never another database nor the server's own.
        [Fact]
        public async Task Completion_has_only_the_connected_database()
        {
            var completion = await GetCompletionAsync();

            Assert.Equal(["smoke"], Texts(completion, "searchPath"));
            Assert.Equal(["smoke"], Texts(completion, "schemas"));
            Assert.All(completion.GetProperty("relations").EnumerateArray(), relation => Assert.Equal("smoke", relation.GetProperty("schema").GetString()));
            Assert.DoesNotContain("ref_t", RelationNames(completion));
            Assert.False(completion.GetProperty("truncated").GetBoolean());
        }

        // The containers run with lower_case_table_names 0, the default on Linux: table names are case-sensitive.
        [Fact]
        public async Task Names_are_case_sensitive_with_lower_case_table_names_0()
        {
            var completion = await GetCompletionAsync();

            Assert.True(completion.GetProperty("caseSensitive").GetBoolean());
        }

        // A user sees what it has a right on: the columns it may read, and no routines without EXECUTE.
        [Fact]
        public async Task A_user_sees_only_what_it_has_a_right_on()
        {
            var reader = await GetCompletionAsync(_fixture.ConnectBody(MySqlServerFixture.ReaderUser, MySqlServerFixture.ReaderPassword));
            Assert.Contains("smoke_items", RelationNames(reader));

            var limited = await GetCompletionAsync(_fixture.ConnectBody(MySqlServerFixture.LimitedUser, MySqlServerFixture.LimitedPassword));
            Assert.Equal(["smoke_items"], RelationNames(limited));
            Assert.Equal(["id"], Relation(limited, "smoke_items").GetProperty("columns").Strings("name"));
            Assert.Empty(limited.GetProperty("functions").EnumerateArray());
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlCompletionSchemaTestsOnMySql : MySqlCompletionSchemaTests
    {
        public MySqlCompletionSchemaTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlCompletionSchemaTestsOnMariaDb : MySqlCompletionSchemaTests
    {
        public MySqlCompletionSchemaTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }

        // A sequence is left out, as from the tree; a table with system versioning is a table.
        [Fact]
        public async Task A_sequence_is_left_out_and_a_versioned_table_is_a_table()
        {
            var completion = await GetCompletionAsync();

            Assert.DoesNotContain("schema_numbers", RelationNames(completion));
            Assert.Equal("table", Relation(completion, "schema_versioned").GetProperty("kind").GetString());
        }
    }
}
