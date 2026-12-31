using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // Oracle declares only what its steps have built so far: in 2.21a nothing beyond connecting and browsing.
    public abstract class OracleProviderFeatureTests
    {
        private const string NotAvailable = "Not available for Oracle.";

        private readonly OracleServerFixture _fixture;

        protected OracleProviderFeatureTests(OracleServerFixture fixture) => _fixture = fixture;

        [Theory]
        [InlineData("databaseSchema/completion/{0}?database=SMOKE")]
        [InlineData("databaseSchema/diagram/{0}?database=SMOKE")]
        [InlineData("databaseCommand/createNewTableScript/{0}?database=SMOKE&schema=SMOKE")]
        [InlineData("databaseCommand/createTableScript/{0}?database=SMOKE&schema=SMOKE&table=SMOKE_ITEMS")]
        [InlineData("databaseCommand/viewDefinition/{0}?database=SMOKE&schema=SMOKE&name=SMOKE_ITEMS_VIEW")]
        [InlineData("serverActivity/sessions/{0}")]
        [InlineData("serverActivity/locks/{0}")]
        [InlineData("serverActivity/tableSizes/{0}?database=SMOKE")]
        public async Task What_is_not_built_is_refused(string route)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.GetAsync("/api/" + string.Format(route, connectionId)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal(NotAvailable, await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task Reading_rows_for_editing_and_cancelling_a_query_are_refused()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var rows = await session.Client.PostAsJsonAsync($"/api/tableData/rows/{connectionId}", new { database = "SMOKE", schema = "SMOKE", table = "SMOKE_ITEMS" })
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal(NotAvailable, await rows.ErrorMessageAsync());
            var cancel = await session.Client.PostAsJsonAsync($"/api/serverActivity/cancel/{connectionId}", new { pid = 1 })
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal(NotAvailable, await cancel.ErrorMessageAsync());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Estimate")]
        public async Task A_run_fails_with_the_same_words(string? plan)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var executionId = Guid.NewGuid().ToString();
            object body = plan is null
                ? new { connectionId, databaseName = "SMOKE", cmdQuery = "select * from smoke_items", executionId }
                : new { connectionId, databaseName = "SMOKE", cmdQuery = "select * from smoke_items", executionId, plan };

            await session.Client.PostAsJsonAsync("/api/databaseCommand", body).ShouldBeAsync(HttpStatusCode.Accepted);

            var finished = await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(30));
            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.Equal(NotAvailable, finished.GetProperty("error").GetString());
        }

        // Within Oracle the copy itself refuses; from another type, the app does before it gets there.
        [Theory]
        [InlineData("Oracle", "Not available for Oracle.")]
        [InlineData("PostgreSQL", "Copying a table from PostgreSQL to Oracle is not supported yet.")]
        public async Task A_copy_fails_with_the_reason(string source, string expected)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var targetConnectionId = await _fixture.ConnectAsync(session);
            var sourceConnectionId = source == "Oracle" ? targetConnectionId : await session.ConnectAsync();
            await using var hub = await session.ListenAsync();
            var copyId = Guid.NewGuid().ToString();

            var response = await session.Client.PostAsJsonAsync("/api/tableCopy", new
            {
                copyId,
                sourceConnectionId,
                sourceDatabase = source == "Oracle" ? "SMOKE" : AppFixture.Database,
                sourceSchema = source == "Oracle" ? "SMOKE" : "public",
                sourceTable = source == "Oracle" ? "SMOKE_ITEMS" : "smoke_items",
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
            Assert.Equal(expected, finished.GetProperty("error").GetString());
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
            Assert.Empty(oracle.GetProperty("features").EnumerateArray());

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
