using MDBNavigator.API.Tests.Infrastructure;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The script endpoints on the fixture's shop.db; mirrors MySqlScriptTests. That the scripts make the same objects again is in the
    // provider's unit tests (SqliteScriptGeneratorTests).
    [Collection(SqliteCollection.Name)]
    public class SqliteScriptTests
    {
        private readonly SqliteAppFixture _fixture;

        public SqliteScriptTests(SqliteAppFixture fixture) => _fixture = fixture;

        private async Task<string> ScriptAsync(string route, string query, HttpStatusCode expected = HttpStatusCode.OK)
        {
            using var client = await _fixture.NewUserAsync();
            var connectionId = await SqliteAppFixture.ConnectAsync(client);

            var response = await client.GetAsync($"/api/databaseCommand/{route}/{connectionId}?database={SqliteAppFixture.Database}&{query}").ShouldBeAsync(expected);

            return await response.Content.ReadAsStringAsync();
        }

        [Theory]
        [InlineData("tableRecordsScript", "schema=main&table=order%20line&recordsNumber=100", "SELECT * FROM \"order line\" LIMIT 100;")]
        [InlineData("tableRecordsScript", "schema=main&table=customer&recordsNumber=-1", "SELECT * FROM \"customer\";")]
        [InlineData("createNewTableScript", "schema=main", "CREATE TABLE \"MyTable\"\n(\n    \"Id\" integer PRIMARY KEY\n);")]
        [InlineData("createTableScript", "schema=main&table=customer",
            "CREATE TABLE customer (id integer primary key, email varchar(200) not null unique, note);\n")]
        [InlineData("dropTableScript", "schema=main&table=order%20line", "DROP TABLE \"order line\";")]
        [InlineData("insertTableScript", "schema=main&table=customer", "INSERT INTO \"customer\" (\"id\", \"email\", \"note\")\nVALUES (NULL, NULL, NULL);")]
        [InlineData("createViewScript", "schema=main", "CREATE VIEW \"MyView\" AS\nSELECT 1 AS \"Id\", 'your query here' AS \"Name\";")]
        [InlineData("dropViewScript", "schema=main&name=customer_view", "DROP VIEW \"customer_view\";")]
        public async Task Script_endpoints_return_the_script(string route, string query, string expected)
        {
            Assert.Equal(expected, await ScriptAsync(route, query));
        }

        [Fact]
        public async Task A_table_with_its_index_and_a_view_with_its_drop()
        {
            Assert.EndsWith("\n    constraint pk_line primary key (order_id, line));\n\nCREATE INDEX ix_price on \"order line\"(price);\n",
                (await ScriptAsync("createTableScript", "schema=main&table=order%20line")).ReplaceLineEndings("\n"));
            Assert.EndsWith("BEGIN;\nDROP VIEW IF EXISTS \"customer_view\";\n\nCREATE VIEW customer_view as select id, email from customer;\n\nCOMMIT;\n",
                await ScriptAsync("viewDefinition", "schema=main&name=customer_view"));
        }

        [Theory]
        [InlineData("createTableScript", "schema=main&table=nosuch")]
        [InlineData("createTableScript", "schema=main&table=customer_view")]
        [InlineData("insertTableScript", "schema=main&table=nosuch")]
        [InlineData("dropTableScript", "schema=main&table=nosuch")]
        [InlineData("viewDefinition", "schema=main&name=customer")]
        public async Task An_object_that_does_not_exist_answers_404(string route, string query)
        {
            await ScriptAsync(route, query, HttpStatusCode.NotFound);
        }

        [Theory]
        [InlineData("dropTableScript", "schema=main&table=%20")]
        [InlineData("dropTableScript", "schema=shop.db&table=customer")]
        [InlineData("createNewTableScript", "schema=shop.db")]
        public async Task An_empty_name_and_another_schema_than_main_answer_400(string route, string query)
        {
            await ScriptAsync(route, query, HttpStatusCode.BadRequest);
        }

        // The files are read-only: the script is shown all the same, and SQLite says why it doesn't run.
        [Fact]
        public async Task A_script_that_writes_fails_with_SQLites_message()
        {
            var run = await SqliteAppFixture.RunAsync(_fixture.Factory, await ScriptAsync("viewDefinition", "schema=main&name=customer_view"));

            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.Contains("attempt to write a readonly database", run.Finished.GetProperty("error").GetString());
            // BEGIN and DROP.
            Assert.Equal(2, run.Statements.Count);
        }
    }
}
