using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The tree's objects of the fixture's shop.db.
    [Collection(SqliteCollection.Name)]
    public class SqliteSchemaTests
    {
        private readonly SqliteAppFixture _fixture;

        public SqliteSchemaTests(SqliteAppFixture fixture) => _fixture = fixture;

        // A fresh user and connection per fact; returns the body of the GET, which never names the folder.
        private async Task<JsonElement> GetAsync(Func<string, string> route)
        {
            using var client = await _fixture.NewUserAsync();
            var id = await SqliteAppFixture.ConnectAsync(client);
            var body = await (await client.GetAsync("/api/databaseSchema/" + route(id)).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.DoesNotContain(Path.GetFileName(_fixture.Folder), body.GetRawText());
            return body;
        }

        private Task<JsonElement> DefinitionAsync(string table)
            => GetAsync(id => $"tableDefinition/{id}?database=shop.db&schema=main&table={Uri.EscapeDataString(table)}");

        private static string[] Columns(JsonElement definition)
            => definition.GetProperty("columns").EnumerateArray()
                .Select(c => $"{c.GetProperty("columnName").GetString()}|{c.GetProperty("dataType").GetString()}|{c.GetProperty("isNullable").GetBoolean()}|{c.GetProperty("maxLength").ValueKind}")
                .ToArray();

        private static string[] Indexes(JsonElement definition)
            => definition.GetProperty("indexes").EnumerateArray()
                .Select(i => $"{i.GetProperty("indexName").GetString()}|{i.GetProperty("isUnique").GetBoolean()}|{i.GetProperty("indexType").GetInt32()}")
                .ToArray();

        private static string[] Constraints(JsonElement definition)
            => definition.GetProperty("constraints").EnumerateArray()
                .Select(c => $"{c.GetProperty("constraintName").GetString()}|{c.GetProperty("constraintType").GetString()}")
                .ToArray();

        [Fact]
        public async Task Databases_are_the_folders_files()
        {
            var databases = (await GetAsync(id => $"databases/{id}")).GetProperty("databases");

            Assert.Equal(["second.sqlite", "shop.db"], databases.Strings("name"));
            Assert.Equal(databases.Strings("name"), databases.Strings("internalId"));
        }

        [Fact]
        public async Task Tables_and_views_are_in_main()
        {
            var tables = await GetAsync(id => $"tables/{id}?database=shop.db");
            var views = await GetAsync(id => $"views/{id}?database=shop.db");

            Assert.Equal("shop.db", tables.GetProperty("dataSource").GetString());
            Assert.Equal(["customer", "order line"], tables.GetProperty("tables").Strings("name"));
            Assert.Equal(["main", "main"], tables.GetProperty("tables").Strings("databaseSchema"));
            Assert.Equal(["customer_view"], views.GetProperty("views").Strings("name"));
        }

        [Theory]
        [InlineData("storedProcedures")]
        [InlineData("functions")]
        public async Task There_are_no_routines(string kind)
        {
            Assert.Empty((await GetAsync(id => $"{kind}/{id}?database=shop.db")).GetProperty("procedures").EnumerateArray());
        }

        [Fact]
        public async Task The_definition_of_a_table()
        {
            var definition = await DefinitionAsync("customer");

            Assert.Equal(["id|INTEGER|False|Null", "email|varchar(200)|False|Null", "note||True|Null"], Columns(definition));
            Assert.Equal(["sqlite_autoindex_customer_1|True|3"], Indexes(definition));
            Assert.Equal(["(id)|PRIMARY KEY", "(email)|UNIQUE"], Constraints(definition));
        }

        [Fact]
        public async Task The_definition_of_a_table_with_named_constraints()
        {
            var definition = await DefinitionAsync("order line");

            // INT in capitals: SQLite gives its own common names like that.
            Assert.Equal(["order_id|INT|True|Null", "line|INT|True|Null", "customer_id|INT|True|Null", "price|numeric(10,2)|True|Null"], Columns(definition));
            Assert.Equal(["sqlite_autoindex_order line_1|True|2", "ix_price|False|0"], Indexes(definition));
            Assert.Equal(["pk_line|PRIMARY KEY", "fk_customer|FOREIGN KEY", "(price > 0)|CHECK"], Constraints(definition));
        }
    }
}
