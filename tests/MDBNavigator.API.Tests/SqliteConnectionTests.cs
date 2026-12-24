using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    [Collection(SqliteCollection.Name)]
    public class SqliteConnectionTests
    {
        private readonly SqliteAppFixture _fixture;

        public SqliteConnectionTests(SqliteAppFixture fixture) => _fixture = fixture;

        private static Task<HttpResponseMessage> ConnectAsync(HttpClient client, object body)
            => client.PostAsJsonAsync("/api/databaseConnection/connect", body);

        private static void AssertIsSqliteConnection(JsonElement connected)
        {
            Assert.Equal("SQLite", connected.GetProperty("connectionName").GetString());
            Assert.Equal("SQLite", connected.GetProperty("serverType").GetString());
            Assert.Equal("", connected.GetProperty("serverName").GetString());
            Assert.Equal("", connected.GetProperty("userName").GetString());
            Assert.Equal(0, connected.GetProperty("port").GetInt32());
            Assert.Equal(JsonValueKind.Null, connected.GetProperty("databaseName").ValueKind);
            Assert.Equal(JsonValueKind.Null, connected.GetProperty("encryption").ValueKind);
            Assert.True(connected.GetProperty("trustServerCertificate").GetBoolean());
            Assert.Equal(JsonValueKind.Null, connected.GetProperty("hostNameInCertificate").ValueKind);
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant", "Diagram", "Plan", "CopyToOtherTypes"], connected.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()));
        }

        [Fact]
        public async Task Settings_say_that_SQLite_is_offered()
        {
            using var client = await _fixture.NewUserAsync();
            var settings = await (await client.GetAsync("/api/auth/settings").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.True(settings.GetProperty("sqliteEnabled").GetBoolean());
        }

        [Fact]
        public async Task A_connection_has_a_name_and_nothing_else()
        {
            using var client = await _fixture.NewUserAsync();
            var connected = await (await ConnectAsync(client, SqliteAppFixture.ConnectBody()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            AssertIsSqliteConnection(connected);
        }

        // Also for an id the server doesn't know, as for the other types.
        [Fact]
        public async Task A_reconnect_keeps_the_id()
        {
            using var client = await _fixture.NewUserAsync();
            var id = await SqliteAppFixture.ConnectAsync(client);

            foreach (var asked in new[] { id, "unknown-id" })
            {
                var reconnected = await (await client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{asked}", SqliteAppFixture.ConnectBody())
                    .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.Equal(asked, reconnected.GetProperty("connectionId").GetString());
                AssertIsSqliteConnection(reconnected);
            }
        }

        [Theory]
        [InlineData("localhost", 0, "", "")]
        [InlineData("", 1, "", "")]
        [InlineData("", 0, "u", "")]
        [InlineData("", 0, "", "p")]
        public async Task A_host_a_port_a_user_or_a_password_is_refused(string host, int port, string user, string password)
        {
            using var client = await _fixture.NewUserAsync();
            var body = SqliteAppFixture.ConnectBody(null, host, port, user, password);
            Assert.Equal("Connection failed: A SQLite connection has no host, port, user or password.",
                await (await ConnectAsync(client, body).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
            Assert.Equal("Reconnection failed: A SQLite connection has no host, port, user or password.",
                await (await client.PostAsJsonAsync("/api/databaseConnection/reconnect/x", body).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
        }

        [Theory]
        [InlineData("prefer", null, null)]
        [InlineData("rot13", null, null)]
        [InlineData(null, true, null)]
        [InlineData(null, false, null)]
        [InlineData(null, null, "x")]
        public async Task An_encryption_field_is_refused(string? encryption, bool? trustServerCertificate, string? hostNameInCertificate)
        {
            using var client = await _fixture.NewUserAsync();
            var body = new { serverType = "SQLite", serverName = "", port = 0, userName = "", password = "", encryption, trustServerCertificate, hostNameInCertificate };
            Assert.Contains("A SQLite connection has no encryption.",
                await (await ConnectAsync(client, body).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
            Assert.Equal("Reconnection failed: A SQLite connection has no encryption.",
                await (await client.PostAsJsonAsync("/api/databaseConnection/reconnect/x", body).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
        }

        [Theory]
        [InlineData("../app/mdb.db", "Connection failed: There is no database \"../app/mdb.db\" in the server's folder for SQLite files.")]
        [InlineData("text.db", "Connection failed: Error 26: file is not a database")]
        public async Task A_database_that_cannot_be_opened_fails_the_connect(string databaseName, string message)
        {
            using var client = await _fixture.NewUserAsync();
            Assert.Equal(message,
                await (await ConnectAsync(client, SqliteAppFixture.ConnectBody(databaseName)).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
        }

        [Fact]
        public async Task Without_a_folder_there_is_no_SQLite()
        {
            using var factory = new ApiFactory();
            using (var client = await SqliteAppFixture.NewUserAsync(factory))
            {
                var settings = await (await client.GetAsync("/api/auth/settings").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.False(settings.GetProperty("sqliteEnabled").GetBoolean());
                Assert.Equal("Connection failed: No provider registered for server type 'SQLite'.",
                    await (await ConnectAsync(client, SqliteAppFixture.ConnectBody()).ShouldBeAsync(HttpStatusCode.BadRequest)).ErrorMessageAsync());
            }
            await factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            File.Delete(factory.AppDbPath);
        }

        [Fact]
        public async Task A_SQLite_connection_cannot_be_saved()
        {
            using var client = await _fixture.NewUserAsync();
            var body = new { name = "Files", serverType = "SQLite", serverName = "", port = 0, userName = "", databaseName = (string?)null, color = (string?)null, rememberPassword = false };
            var response = await client.PostAsJsonAsync("/api/savedConnections", body).ShouldBeAsync(HttpStatusCode.BadRequest);
            // Parsed: in the body's text the apostrophe is escaped.
            Assert.Contains("A SQLite connection can't be saved.", (await response.JsonAsync()).ToString().Replace("\\u0027", "'"));
        }
    }
}
