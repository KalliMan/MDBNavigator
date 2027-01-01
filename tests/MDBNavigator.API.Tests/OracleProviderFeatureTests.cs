using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // Oracle declares only what its steps have built so far: connecting and browsing, running queries (2.21b), the scripts from the
    // tree (2.21e), autocomplete and the assistant (2.21f), the diagram (2.21g), plans (2.21h), the server's activity (2.21i), editing a
    // table's rows (2.21j), copies between Oracle's schemas and imports (2.21k).
    public abstract class OracleProviderFeatureTests
    {
        private readonly OracleServerFixture _fixture;

        protected OracleProviderFeatureTests(OracleServerFixture fixture) => _fixture = fixture;

        // The app refuses it before it gets to the provider.
        [Fact]
        public async Task A_copy_from_another_type_fails_with_the_reason()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var targetConnectionId = await _fixture.ConnectAsync(session);
            var sourceConnectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();
            var copyId = Guid.NewGuid().ToString();

            var response = await session.Client.PostAsJsonAsync("/api/tableCopy", new
            {
                copyId,
                sourceConnectionId,
                sourceDatabase = AppFixture.Database,
                sourceSchema = "public",
                sourceTable = "smoke_items",
                targetConnectionId,
                targetDatabase = "SMOKE",
                targetSchema = "SMOKE",
                targetTable = "SCHEMA_COPY",
                mode = "Create"
            });
            var answer = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Accepted, answer);

            var finished = await hub.WaitForCopyFinishedAsync(copyId, TimeSpan.FromSeconds(30));
            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.Equal("Copying a table from PostgreSQL to Oracle is not supported yet.", finished.GetProperty("error").GetString());
        }

        [Fact]
        public async Task PostgreSQL_and_Oracle_side_by_side()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var pg = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.App.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var oracle = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(ProviderFeatureNames.All, pg.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "CancelQuery", "EditData", "CopyTable", "ImportCsv"], oracle.GetProperty("features").EnumerateArray().Select(f => f.GetString()));

            var pgTables = await (await session.Client
                .GetAsync($"/api/databaseSchema/tables/{pg.GetProperty("connectionId").GetString()}?database=postgres")
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var oracleTables = await (await session.Client
                .GetAsync($"/api/databaseSchema/tables/{oracle.GetProperty("connectionId").GetString()}?database=SMOKE")
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Contains("smoke_items", pgTables.GetProperty("tables").Strings("name"));
            Assert.Contains("SMOKE_ITEMS", oracleTables.GetProperty("tables").Strings("name"));
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleProviderFeatureTestsOnFree : OracleProviderFeatureTests
    {
        public OracleProviderFeatureTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleProviderFeatureTestsOnXe : OracleProviderFeatureTests
    {
        public OracleProviderFeatureTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
