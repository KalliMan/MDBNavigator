using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // MS SQL Server declares no feature in 2.8b: the connect result lists none, and every endpoint behind a feature is
    // refused. ProviderFeatureNames.All (ProviderFeatureTests.cs) is PostgreSQL's list.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerProviderFeatureTests
    {
        private const string NotAvailable = "Not available for MS SQL Server.";

        private readonly SqlServerAppFixture _fixture;

        public SqlServerProviderFeatureTests(SqlServerAppFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_SQL_Server_connection_has_no_features_yet()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var connected = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Empty(connected.GetProperty("features").EnumerateArray());
        }

        [Fact]
        public async Task A_reconnect_lists_none_either()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var reconnected = await (await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(connectionId, reconnected.GetProperty("connectionId").GetString());
            Assert.Empty(reconnected.GetProperty("features").EnumerateArray());
        }

        [Theory]
        [InlineData("databaseCommand/tableRecordsScript/{0}?database=smoke&schema=dbo&table=smoke_items&recordsNumber=10")]
        [InlineData("databaseSchema/completion/{0}?database=smoke")]
        [InlineData("databaseSchema/diagram/{0}?database=smoke")]
        [InlineData("serverActivity/sessions/{0}")]
        [InlineData("serverActivity/locks/{0}")]
        [InlineData("serverActivity/tableSizes/{0}?database=smoke")]
        public async Task An_endpoint_of_a_missing_feature_is_refused(string route)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.GetAsync("/api/" + string.Format(route, connectionId)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal(NotAvailable, await response.ErrorMessageAsync());
        }

        // The endpoints that take a body (Edit Data, ending a session, a CSV import). Each body is valid, so the refusal
        // comes from the provider's part, not from a validator.
        [Theory]
        [InlineData("tableData/rows/{0}")]
        [InlineData("tableData/script/{0}")]
        [InlineData("tableData/apply/{0}")]
        [InlineData("serverActivity/terminate/{0}")]
        [InlineData("csvImport/script/{0}")]
        [InlineData("csvImport/import/{0}")]
        public async Task A_post_to_a_missing_feature_is_refused(string route)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var url = "/api/" + string.Format(route, connectionId);

            var response = await (route.StartsWith("csvImport/")
                ? session.Client.PostAsync(url, CsvUpload())
                : session.Client.PostAsJsonAsync(url, route.StartsWith("serverActivity/") ? new { pid = 1 } : TableChanges()))
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal(NotAvailable, await response.ErrorMessageAsync());
        }

        private static object TableChanges() => new
        {
            database = "smoke",
            schema = "dbo",
            table = "smoke_items",
            changes = new[] { new { kind = "Insert", key = (string[]?)null, cells = new[] { new { column = "id", value = (string?)"3", original = (string?)null } } } }
        };

        private static MultipartFormDataContent CsvUpload()
        {
            var options = new
            {
                database = "smoke",
                schema = "dbo",
                table = "csv_target",
                mode = "Create",
                delimiter = "Comma",
                hasHeader = true,
                emptyAsNull = true,
                columns = new[] { new { source = 0, name = "id", type = "Integer" } },
                sampleIsWholeFile = true
            };
            return new MultipartFormDataContent
            {
                { new StringContent(JsonSerializer.Serialize(options), Encoding.UTF8, "application/json"), "options" },
                { new ByteArrayContent(Encoding.UTF8.GetBytes("id\n1\n")), "file", "data.csv" }
            };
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
        public async Task A_run_fails_over_the_hub()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var executionId = Guid.NewGuid().ToString();

            await session.Client.PostAsJsonAsync("/api/databaseCommand",
                    new { connectionId, databaseName = "smoke", cmdQuery = "select 1", executionId })
                .ShouldBeAsync(HttpStatusCode.Accepted);

            var finished = await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(30));
            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.Equal(NotAvailable, finished.GetProperty("error").GetString());
        }

        [Fact]
        public async Task A_plan_run_fails_over_the_hub()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var executionId = Guid.NewGuid().ToString();

            await session.Client.PostAsJsonAsync("/api/databaseCommand",
                    new { connectionId, databaseName = "smoke", cmdQuery = "select 1", executionId, plan = "Estimate" })
                .ShouldBeAsync(HttpStatusCode.Accepted);

            var finished = await hub.WaitForFinishedAsync(executionId, TimeSpan.FromSeconds(30));
            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.Equal(NotAvailable, finished.GetProperty("error").GetString());
        }

        [Fact]
        public async Task A_table_copy_fails_over_the_hub()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var copyId = Guid.NewGuid().ToString();

            await session.Client.PostAsJsonAsync("/api/tableCopy", new
            {
                copyId,
                sourceConnectionId = connectionId,
                sourceDatabase = "smoke",
                sourceSchema = "dbo",
                sourceTable = "smoke_items",
                targetConnectionId = connectionId,
                targetDatabase = "smoke",
                targetSchema = "dbo",
                targetTable = "smoke_items_copy",
                mode = "Create"
            }).ShouldBeAsync(HttpStatusCode.Accepted);

            var finished = await hub.WaitForCopyFinishedAsync(copyId, TimeSpan.FromSeconds(30));
            Assert.Equal("Failed", finished.GetProperty("status").GetString());
            Assert.Equal(NotAvailable, finished.GetProperty("error").GetString());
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
            Assert.Empty(mssql.GetProperty("features").EnumerateArray());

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
