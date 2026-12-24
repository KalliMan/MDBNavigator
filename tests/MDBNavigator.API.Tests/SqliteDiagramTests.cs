using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The diagram over HTTP. What it draws and leaves out is in the provider's own SqliteDiagramTests, which need no API.
    [Collection(SqliteCollection.Name)]
    public class SqliteDiagramTests
    {
        private readonly SqliteAppFixture _fixture;

        public SqliteDiagramTests(SqliteAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task The_diagram_has_the_tables_and_the_key_between_them()
        {
            using var client = await _fixture.NewUserAsync();
            var id = await SqliteAppFixture.ConnectAsync(client);

            var diagram = await (await client.GetAsync($"/api/databaseSchema/diagram/{id}?database={SqliteAppFixture.Database}")
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal("shop.db", diagram.GetProperty("databaseName").GetString());
            Assert.Equal("shop.db", diagram.GetProperty("dataSource").GetString());
            Assert.False(diagram.GetProperty("truncated").GetBoolean());
            var tables = diagram.GetProperty("tables");
            Assert.Equal(["customer", "order line"], tables.Strings("name"));
            Assert.Equal(["main", "main"], tables.Strings("schema"));
            Assert.Equal(
                ["id|INTEGER|False|True", "email|varchar(200)|False|False", "note||True|False"],
                tables[0].GetProperty("columns").EnumerateArray().Select(c =>
                    $"{c.GetProperty("name").GetString()}|{c.GetProperty("dataType").GetString()}|{c.GetProperty("isNullable").GetBoolean()}|{c.GetProperty("isPrimaryKey").GetBoolean()}"));

            var key = Assert.Single(diagram.GetProperty("foreignKeys").EnumerateArray());
            Assert.Equal(
                """{"name":"fk_customer","fromSchema":"main","fromTable":"order line","fromColumns":["customer_id"],"toSchema":"main","toTable":"customer","toColumns":["id"]}""",
                JsonSerializer.Serialize(key));
        }
    }
}
