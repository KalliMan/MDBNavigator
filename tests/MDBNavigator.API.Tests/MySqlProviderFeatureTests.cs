using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // MySQL and MariaDB declare the features of the steps built so far (2.10b: RunQueries, 2.10e: Scripts, 2.10f: Autocomplete and
    // Assistant, 2.10g: Diagram, 2.10h: Plan), so the endpoints of the others refuse; each later step of 2.10 adds its own.
    // Mirrors SqlServerProviderFeatureTests.
    public abstract class MySqlProviderFeatureTests
    {
        private const string NotAvailable = "Not available for MySQL.";

        private readonly MySqlServerFixture _fixture;

        protected MySqlProviderFeatureTests(MySqlServerFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_connect_lists_what_is_built()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var connected = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan"], connected.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        }

        [Fact]
        public async Task A_reconnect_lists_the_same()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var reconnected = await (await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(connectionId, reconnected.GetProperty("connectionId").GetString());
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan"], reconnected.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        }

        [Theory]
        [InlineData("serverActivity/sessions/{0}")]
        public async Task What_isnt_built_yet_is_refused(string route)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.GetAsync("/api/" + string.Format(route, connectionId)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal(NotAvailable, await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task Cancelling_a_query_is_refused()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.PostAsJsonAsync($"/api/serverActivity/cancel/{connectionId}", new { pid = 1 })
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal(NotAvailable, await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task PostgreSQL_and_MySQL_side_by_side()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var pg = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.App.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var mysql = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(ProviderFeatureNames.All, pg.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan"], mysql.GetProperty("features").EnumerateArray().Select(f => f.GetString()));

            var pgTables = await (await session.Client
                .GetAsync($"/api/databaseSchema/tables/{pg.GetProperty("connectionId").GetString()}?database=postgres")
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var mysqlTables = await (await session.Client
                .GetAsync($"/api/databaseSchema/tables/{mysql.GetProperty("connectionId").GetString()}?database=smoke")
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Contains(pgTables.GetProperty("tables").EnumerateArray(), t =>
                t.GetProperty("databaseSchema").GetString() == "public" && t.GetProperty("name").GetString() == "smoke_items");
            Assert.Contains(mysqlTables.GetProperty("tables").EnumerateArray(), t =>
                t.GetProperty("databaseSchema").GetString() == "smoke" && t.GetProperty("name").GetString() == "smoke_items");
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlProviderFeatureTestsOnMySql : MySqlProviderFeatureTests
    {
        public MySqlProviderFeatureTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlProviderFeatureTestsOnMariaDb : MySqlProviderFeatureTests
    {
        public MySqlProviderFeatureTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
