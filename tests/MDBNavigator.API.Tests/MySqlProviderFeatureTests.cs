using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // MySQL and MariaDB declare the features of the steps built so far (2.10b: RunQueries, 2.10e: Scripts, 2.10f: Autocomplete and
    // Assistant, 2.10g: Diagram, 2.10h: Plan, 2.10i: ServerActivity and CancelQuery, 2.10j: EditData, 2.10k: CopyTable), so the endpoints of the others refuse; each
    // later step of 2.10 adds its own.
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

            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "CancelQuery", "EditData", "CopyTable"], connected.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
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
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "CancelQuery", "EditData", "CopyTable"], reconnected.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        }

        // A CSV import (2.10l) has a body that is valid, so the refusal comes from the provider's part, not from a validator.
        [Fact]
        public async Task What_isnt_built_yet_is_refused()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.PostAsync($"/api/csvImport/script/{connectionId}", CsvUpload()).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal(NotAvailable, await response.ErrorMessageAsync());
        }

        private static MultipartFormDataContent CsvUpload()
        {
            var options = new
            {
                database = MySqlServerFixture.Database,
                schema = MySqlServerFixture.Database,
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
        public async Task PostgreSQL_and_MySQL_side_by_side()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var pg = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.App.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var mysql = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.Equal(ProviderFeatureNames.All, pg.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "ServerActivity", "CancelQuery", "EditData", "CopyTable"], mysql.GetProperty("features").EnumerateArray().Select(f => f.GetString()));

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
