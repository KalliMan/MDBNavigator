using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;

namespace MDBNavigator.API.Tests
{
    // The encryption options (2.9) against the PostgreSQL container, which has no TLS: what it refuses, what it accepts,
    // and the fields on connect, reconnect and saved connections. A certificate that is accepted needs a trusted one, which
    // only the image's own check can have (tools/tls-check); the SQL Server twin is SqlServerEncryptionTests.
    [Collection(ApiCollection.Name)]
    public class EncryptionTests
    {
        private readonly AppFixture _fixture;

        public EncryptionTests(AppFixture fixture) => _fixture = fixture;

        private object ConnectBody(object? encryption = null, bool? trustServerCertificate = null, string? hostNameInCertificate = null, string serverType = "PostgreSQL") => new
        {
            serverType,
            serverName = _fixture.PgHost,
            port = _fixture.PgPort,
            userName = AppFixture.PgUser,
            password = AppFixture.PgPassword,
            databaseName = AppFixture.Database,
            encryption,
            trustServerCertificate,
            hostNameInCertificate
        };

        private object SavedBody(string name, object? encryption = null, string serverType = "PostgreSQL", bool? trustServerCertificate = null,
            string? hostNameInCertificate = null, bool rememberPassword = false, string? password = null) => new
        {
            name,
            serverType,
            serverName = _fixture.PgHost,
            port = _fixture.PgPort,
            databaseName = AppFixture.Database,
            userName = AppFixture.PgUser,
            rememberPassword,
            password,
            encryption,
            trustServerCertificate,
            hostNameInCertificate
        };

        [Fact]
        public async Task Without_the_fields_the_connection_is_prefer_and_trusting_as_before()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody()).ShouldBeAsync(HttpStatusCode.OK);

            var connection = await response.JsonAsync();
            Assert.Equal("prefer", connection.GetProperty("encryption").GetString());
            Assert.True(connection.GetProperty("trustServerCertificate").GetBoolean());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, connection.GetProperty("hostNameInCertificate").ValueKind);
        }

        [Fact]
        public async Task Prefer_connects_to_a_server_without_TLS_and_null_fields_mean_the_default()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody("prefer")).ShouldBeAsync(HttpStatusCode.OK);

            Assert.Equal("prefer", (await response.JsonAsync()).GetProperty("encryption").GetString());
        }

        [Theory]
        [InlineData("require")]
        [InlineData("verify-full")]
        public async Task A_server_without_TLS_is_refused_when_encryption_is_required(string mode)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody(mode)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.StartsWith("Connection failed: ", await response.ErrorMessageAsync());
        }

        [Theory]
        [InlineData("strict", "PostgreSQL")]
        [InlineData("mandatory", "PostgreSQL")]
        [InlineData("verify-full", "MS SQL Server")]
        [InlineData("prefer", "MS SQL Server")]
        [InlineData("nonsense", "PostgreSQL")]
        [InlineData("Prefer", "PostgreSQL")]
        [InlineData("verify-ca", "PostgreSQL")]
        public async Task A_mode_of_the_other_server_type_or_an_unknown_one_is_refused_on_connect_and_reconnect(string mode, string serverType)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            var expected = serverType == "PostgreSQL" ? "Encryption must be prefer, require or verify-full." : "Encryption must be mandatory or strict.";

            var connect = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody(mode, serverType: serverType))
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            var reconnect = await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", ConnectBody(mode, serverType: serverType))
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains(expected, await connect.ErrorMessageAsync());
            Assert.Contains(expected, await reconnect.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_bad_certificate_name_is_refused_on_connect_reconnect_and_save()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            const string expected = "The certificate name may contain only letters, digits, '.', '-' and '_' (at most 253 characters).";

            var connect = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect",
                ConnectBody("strict", hostNameInCertificate: "not a name", serverType: "MS SQL Server")).ShouldBeAsync(HttpStatusCode.BadRequest);
            var reconnect = await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}",
                ConnectBody("mandatory", false, "not a name", "MS SQL Server")).ShouldBeAsync(HttpStatusCode.BadRequest);
            var save = await session.Client.PostAsJsonAsync("/api/savedConnections",
                SavedBody("Bad name", "strict", "MS SQL Server", hostNameInCertificate: new string('a', 254))).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains(expected, await connect.ErrorMessageAsync());
            Assert.Contains(expected, await reconnect.ErrorMessageAsync());
            Assert.Contains(expected, await save.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_saved_connection_keeps_and_returns_its_choice()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var created = await session.Client.PostAsJsonAsync("/api/savedConnections", SavedBody("Verified", "verify-full", trustServerCertificate: true, hostNameInCertificate: "ignored.example.com"))
                .ShouldBeAsync(HttpStatusCode.Created);
            var createdJson = await created.JsonAsync();
            var id = createdJson.GetProperty("id").GetGuid();

            // verify-full always checks and takes no name: the stored fields say so, whatever was sent.
            Assert.Equal("verify-full", createdJson.GetProperty("encryption").GetString());
            Assert.False(createdJson.GetProperty("trustServerCertificate").GetBoolean());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, createdJson.GetProperty("hostNameInCertificate").ValueKind);

            var read = await (await session.Client.GetAsync($"/api/savedConnections/{id}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal("verify-full", read.GetProperty("encryption").GetString());

            var changed = await session.Client.PutAsJsonAsync($"/api/savedConnections/{id}", SavedBody("Verified", "require")).ShouldBeAsync(HttpStatusCode.OK);
            var changedJson = await changed.JsonAsync();
            Assert.Equal("require", changedJson.GetProperty("encryption").GetString());
            Assert.True(changedJson.GetProperty("trustServerCertificate").GetBoolean());

            var list = await (await session.Client.GetAsync("/api/savedConnections").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal("require", list.EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == id).GetProperty("encryption").GetString());
        }

        [Fact]
        public async Task A_saved_connection_without_the_fields_gets_the_default()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var created = await session.Client.PostAsJsonAsync("/api/savedConnections", SavedBody("Default")).ShouldBeAsync(HttpStatusCode.Created);

            var json = await created.JsonAsync();
            Assert.Equal("prefer", json.GetProperty("encryption").GetString());
            Assert.True(json.GetProperty("trustServerCertificate").GetBoolean());
        }

        [Theory]
        [InlineData("strict", "PostgreSQL")]
        [InlineData("verify-full", "MS SQL Server")]
        [InlineData("nonsense", "PostgreSQL")]
        public async Task A_wrong_choice_is_refused_on_save_and_change(string mode, string serverType)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var created = await session.Client.PostAsJsonAsync("/api/savedConnections", SavedBody("Existing")).ShouldBeAsync(HttpStatusCode.Created);
            var id = (await created.JsonAsync()).GetProperty("id").GetGuid();

            await session.Client.PostAsJsonAsync("/api/savedConnections", SavedBody("New", mode, serverType)).ShouldBeAsync(HttpStatusCode.BadRequest);
            await session.Client.PutAsJsonAsync($"/api/savedConnections/{id}", SavedBody("Existing", mode, serverType)).ShouldBeAsync(HttpStatusCode.BadRequest);
        }

        [Fact]
        public async Task A_weaker_choice_forgets_the_remembered_password_and_a_stronger_one_keeps_it()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var created = await session.Client.PostAsJsonAsync("/api/savedConnections",
                SavedBody("Remembered", "require", rememberPassword: true, password: AppFixture.PgPassword)).ShouldBeAsync(HttpStatusCode.Created);
            var id = (await created.JsonAsync()).GetProperty("id").GetGuid();

            var stronger = await session.Client.PutAsJsonAsync($"/api/savedConnections/{id}",
                SavedBody("Remembered", "verify-full", rememberPassword: true)).ShouldBeAsync(HttpStatusCode.OK);
            Assert.True((await stronger.JsonAsync()).GetProperty("hasPassword").GetBoolean());

            var weaker = await session.Client.PutAsJsonAsync($"/api/savedConnections/{id}",
                SavedBody("Remembered", "prefer", rememberPassword: true)).ShouldBeAsync(HttpStatusCode.OK);
            Assert.False((await weaker.JsonAsync()).GetProperty("hasPassword").GetBoolean());
        }

        [Fact]
        public async Task A_remembered_password_is_not_used_with_a_weaker_choice()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var created = await session.Client.PostAsJsonAsync("/api/savedConnections",
                SavedBody("Remembered", "require", rememberPassword: true, password: AppFixture.PgPassword)).ShouldBeAsync(HttpStatusCode.Created);
            var id = (await created.JsonAsync()).GetProperty("id").GetGuid();
            var weaker = new
            {
                serverType = "PostgreSQL", serverName = _fixture.PgHost, port = _fixture.PgPort, userName = AppFixture.PgUser,
                password = "", databaseName = AppFixture.Database, savedConnectionId = id, encryption = "prefer"
            };
            var same = weaker with { encryption = "require" };

            // The container has no TLS, so "require" itself fails, but with its own error: the password was let through.
            var refused = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", weaker).ShouldBeAsync(HttpStatusCode.BadRequest);
            var allowed = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", same).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Password is required.", await refused.ErrorMessageAsync());
            Assert.StartsWith("Connection failed: ", await allowed.ErrorMessageAsync());
        }
    }
}
