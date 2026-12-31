using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // A saved Oracle connection keeps its service name where the others keep a database's name.
    public abstract class OracleSavedConnectionTests
    {
        private readonly OracleServerFixture _fixture;

        protected OracleSavedConnectionTests(OracleServerFixture fixture) => _fixture = fixture;

        private object Saved(string? databaseName) => new
        {
            name = "Saved Oracle",
            serverType = "Oracle",
            serverName = _fixture.Host,
            port = _fixture.Port,
            databaseName,
            userName = OracleServerFixture.User,
            color = (string?)null,
            rememberPassword = true,
            password = OracleServerFixture.Password
        };

        [Fact]
        public async Task A_remembered_password_connects_to_the_saved_service()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var created = await (await session.Client.PostAsJsonAsync("/api/savedConnections", Saved(_fixture.Service))
                .ShouldBeAsync(HttpStatusCode.Created)).JsonAsync();
            Assert.Equal("Oracle", created.GetProperty("serverType").GetString());
            Assert.Equal(_fixture.Service, created.GetProperty("databaseName").GetString());

            var connected = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", new
            {
                serverType = "Oracle",
                serverName = _fixture.Host,
                port = _fixture.Port,
                userName = OracleServerFixture.User,
                password = "",
                databaseName = _fixture.Service,
                savedConnectionId = created.GetProperty("id").GetGuid()
            }).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal("SMOKE", connected.GetProperty("openDatabaseName").GetString());
        }

        [Theory]
        [InlineData(null, "Service name is required.")]
        [InlineData("a b", "The service name may contain only letters, digits, '.', '_', '-', '$' and '#'.")]
        public async Task A_saved_connection_needs_a_service_name(string? databaseName, string expected)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/savedConnections", Saved(databaseName)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains(expected, (await response.Content.ReadAsStringAsync()).Replace("\\u0027", "'"));
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleSavedConnectionTestsOnFree : OracleSavedConnectionTests
    {
        public OracleSavedConnectionTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleSavedConnectionTestsOnXe : OracleSavedConnectionTests
    {
        public OracleSavedConnectionTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
