using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // MS SQL Server declares RunQueries from 2.8c, Scripts from 2.8f, Autocomplete and Assistant from 2.8g, Diagram from
    // 2.8h, Plan from 2.8i, ServerActivity from 2.8j, EditData from 2.8k, CopyTable from 2.8l, ImportCsv from 2.8m, and
    // CopyFromOtherTypes from 2.11c and CopyToOtherTypes from 2.11f: all but CancelQuery, which SQL Server doesn't have, so its
    // endpoint refuses. ProviderFeatureNames.All (ProviderFeatureTests.cs) is PostgreSQL's list.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerProviderFeatureTests
    {
        private const string NotAvailable = "Not available for MS SQL Server.";

        private readonly SqlServerAppFixture _fixture;

        public SqlServerProviderFeatureTests(SqlServerAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_SQL_Server_connection_lists_its_features()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var connected = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "EditData", "CopyTable", "ImportCsv", "CopyToOtherTypes", "CopyFromOtherTypes", "DatabaseScripts"], connected.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()));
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
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "EditData", "CopyTable", "ImportCsv", "CopyToOtherTypes", "CopyFromOtherTypes", "DatabaseScripts"], reconnected.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()));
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
        public async Task PostgreSQL_and_SQL_Server_side_by_side()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var pg = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.App.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var mssql = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(ProviderFeatureNames.All, pg.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "EditData", "CopyTable", "ImportCsv", "CopyToOtherTypes", "CopyFromOtherTypes", "DatabaseScripts"], mssql.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()));

            var pgTables = await (await session.Client
                .GetAsync($"/api/databaseSchema/tables/{pg.GetProperty("connectionId").GetString()}?database=postgres")
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var mssqlTables = await (await session.Client
                .GetAsync($"/api/databaseSchema/tables/{mssql.GetProperty("connectionId").GetString()}?database=smoke")
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Contains(pgTables.GetProperty("tables").EnumerateArray(), t =>
                t.GetProperty("databaseSchema").GetString() == "public" && t.GetProperty("name").GetString() == "smoke_items");
            Assert.Contains(mssqlTables.GetProperty("tables").EnumerateArray(), t =>
                t.GetProperty("databaseSchema").GetString() == "dbo" && t.GetProperty("name").GetString() == "smoke_items");
        }
    }
}
