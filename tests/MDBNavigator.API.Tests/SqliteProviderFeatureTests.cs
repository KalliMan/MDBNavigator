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

            Assert.Equal(["RunQueries"], connected.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()));
        }

        [Theory]
        [InlineData("databaseSchema/diagram/{0}?database=shop.db")]
        [InlineData("databaseSchema/completion/{0}?database=shop.db")]
        [InlineData("databaseCommand/insertTableScript/{0}?database=shop.db&schema=main&table=customer")]
        public async Task What_is_not_built_is_refused(string route)
        {
            using var client = await _fixture.NewUserAsync();
            var id = await SqliteAppFixture.ConnectAsync(client);

            var response = await client.GetAsync("/api/" + string.Format(route, id)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Not available for SQLite.", await response.ErrorMessageAsync());
        }
    }
}
