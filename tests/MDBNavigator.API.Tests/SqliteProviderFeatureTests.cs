using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // SQLite declares only what its steps have built so far (docs/specs/sqlite.md, "Steps"). Mirrors MySqlProviderFeatureTests.
    [Collection(SqliteCollection.Name)]
    public class SqliteProviderFeatureTests
    {
        private readonly SqliteAppFixture _fixture;

        public SqliteProviderFeatureTests(SqliteAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_connect_lists_what_is_built()
        {
            using var client = await _fixture.NewUserAsync();

            var connected = await (await client.PostAsJsonAsync("/api/databaseConnection/connect", SqliteAppFixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "CopyToOtherTypes"], connected.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()));
        }

        [Theory]
        // SQLite has no procedures and functions, so these stay.
        [InlineData("databaseCommand/createStoredProcedureScript/{0}?database=shop.db&schema=main")]
        [InlineData("databaseCommand/createFunctionScript/{0}?database=shop.db&schema=main")]
        [InlineData("databaseCommand/procedureDefinition/{0}?database=shop.db&schema=main&name=customer")]
        [InlineData("databaseCommand/dropProcedureScript/{0}?database=shop.db&schema=main&name=customer")]
        // Only of collections.
        [InlineData("databaseCommand/countDocumentsScript/{0}?database=shop.db&schema=main&table=customer")]
        [InlineData("databaseCommand/renameTableScript/{0}?database=shop.db&schema=main&table=customer")]
        [InlineData("databaseCommand/createNewIndexScript/{0}?database=shop.db&schema=main&table=customer")]
        [InlineData("databaseCommand/indexDefinition/{0}?database=shop.db&schema=main&table=customer&name=a")]
        [InlineData("databaseCommand/dropIndexScript/{0}?database=shop.db&schema=main&table=customer&name=a")]
        // A database is a file here: no script can make or remove one.
        [InlineData("databaseCommand/createDatabaseScript/{0}?database=shop.db")]
        [InlineData("databaseCommand/dropDatabaseScript/{0}?database=shop.db&name=shop.db")]
        [InlineData("databaseCommand/renameDatabaseScript/{0}?database=shop.db&name=shop.db")]
        public async Task What_is_not_built_is_refused(string route)
        {
            using var client = await _fixture.NewUserAsync();
            var id = await SqliteAppFixture.ConnectAsync(client);

            var response = await client.GetAsync("/api/" + string.Format(route, id)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Not available for SQLite.", await response.ErrorMessageAsync());
        }
    }
}
