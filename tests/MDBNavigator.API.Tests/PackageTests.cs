using MDBNavigator.API.Tests.Infrastructure;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // Only Oracle has packages (OracleSchemaTests, OracleScriptTests). Elsewhere the list is empty, and a script is refused.
    [Collection(ApiCollection.Name)]
    public class PackageTests
    {
        private readonly AppFixture _fixture;

        public PackageTests(AppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task The_list_is_empty()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();

            var response = await session.Client.GetAsync($"/api/databaseSchema/packages/{connectionId}?database={AppFixture.Database}").ShouldBeAsync(HttpStatusCode.OK);

            Assert.Empty((await response.JsonAsync()).GetProperty("packages").EnumerateArray());
        }

        [Theory]
        [InlineData("createPackageScript", "schema=public")]
        [InlineData("packageDefinition", "schema=public&name=p")]
        [InlineData("dropPackageScript", "schema=public&name=p")]
        public async Task A_script_is_refused(string route, string query)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();

            var response = await session.Client.GetAsync($"/api/databaseCommand/{route}/{connectionId}?database={AppFixture.Database}&{query}")
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Not available for PostgreSQL.", await response.ErrorMessageAsync());
        }
    }
}
