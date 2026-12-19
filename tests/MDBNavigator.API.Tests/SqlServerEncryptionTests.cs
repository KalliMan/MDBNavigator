using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The encryption options (2.9) against the SQL Server container, whose certificate makes itself: it is never trusted, so
    // checking it must fail, and the default (trusting) must work. Strict can't be tried against this server (see the plan,
    // decision 13), and a certificate that is accepted needs a trusted one (tools/tls-check). The PostgreSQL twin is
    // EncryptionTests.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerEncryptionTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerEncryptionTests(SqlServerAppFixture fixture) => _fixture = fixture;

        private object ConnectBody(string? encryption = null, bool? trustServerCertificate = null, string? hostNameInCertificate = null, string? password = SqlServerAppFixture.SaPassword,
            Guid? savedConnectionId = null) => new
        {
            serverType = "MS SQL Server",
            serverName = _fixture.Host,
            port = _fixture.Port,
            userName = SqlServerAppFixture.SaUser,
            password,
            databaseName = SqlServerAppFixture.Database,
            savedConnectionId,
            encryption,
            trustServerCertificate,
            hostNameInCertificate
        };

        private object SavedBody(string name, string? encryption = null, bool? trustServerCertificate = null, string? hostNameInCertificate = null,
            bool rememberPassword = false, string? password = null) => new
        {
            name,
            serverType = "MS SQL Server",
            serverName = _fixture.Host,
            port = _fixture.Port,
            databaseName = SqlServerAppFixture.Database,
            userName = SqlServerAppFixture.SaUser,
            rememberPassword,
            password,
            encryption,
            trustServerCertificate,
            hostNameInCertificate
        };

        [Fact]
        public async Task The_default_connects_encrypted_without_checking_and_the_result_says_so()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody()).ShouldBeAsync(HttpStatusCode.OK);

            var connection = await response.JsonAsync();
            Assert.Equal("mandatory", connection.GetProperty("encryption").GetString());
            Assert.True(connection.GetProperty("trustServerCertificate").GetBoolean());
            Assert.Equal(JsonValueKind.Null, connection.GetProperty("hostNameInCertificate").ValueKind);
        }

        [Fact]
        public async Task Mandatory_with_the_tick_on_connects_and_a_name_given_is_not_kept()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody("mandatory", true, "other.example.com")).ShouldBeAsync(HttpStatusCode.OK);

            var connection = await response.JsonAsync();
            Assert.True(connection.GetProperty("trustServerCertificate").GetBoolean());
            Assert.Equal(JsonValueKind.Null, connection.GetProperty("hostNameInCertificate").ValueKind);
        }

        [Fact]
        public async Task Checking_the_certificate_of_a_server_that_made_its_own_is_refused_with_a_message_that_says_what_to_do()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody("mandatory", false)).ShouldBeAsync(HttpStatusCode.BadRequest);

            var message = await response.ErrorMessageAsync();
            Assert.StartsWith("Connection failed: The server's certificate", message);
            Assert.Contains("isn't from an authority this server trusts", message);
            Assert.EndsWith("To connect without the check, tick \"Trust server certificate\".", message);
        }

        [Fact]
        public async Task A_refused_certificate_is_also_refused_on_reconnect()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", ConnectBody("mandatory", false))
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("isn't from an authority this server trusts", await response.ErrorMessageAsync());
        }

        [Theory]
        [InlineData("verify-full")]
        [InlineData("require")]
        [InlineData("nonsense")]
        public async Task A_mode_of_PostgreSQL_or_an_unknown_one_is_refused(string mode)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody(mode)).ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("Encryption must be mandatory or strict.", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_saved_connection_keeps_and_returns_its_choice()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var created = await session.Client.PostAsJsonAsync("/api/savedConnections", SavedBody("Checked", "mandatory", false, "  sql.example.com "))
                .ShouldBeAsync(HttpStatusCode.Created);
            var json = await created.JsonAsync();
            var id = json.GetProperty("id").GetGuid();

            Assert.Equal("mandatory", json.GetProperty("encryption").GetString());
            Assert.False(json.GetProperty("trustServerCertificate").GetBoolean());
            Assert.Equal("sql.example.com", json.GetProperty("hostNameInCertificate").GetString());

            var changed = await session.Client.PutAsJsonAsync($"/api/savedConnections/{id}", SavedBody("Checked", "strict", true, "other.example.com"))
                .ShouldBeAsync(HttpStatusCode.OK);
            var changedJson = await changed.JsonAsync();
            // Strict always checks, whatever the box said.
            Assert.Equal("strict", changedJson.GetProperty("encryption").GetString());
            Assert.False(changedJson.GetProperty("trustServerCertificate").GetBoolean());
            Assert.Equal("other.example.com", changedJson.GetProperty("hostNameInCertificate").GetString());

            var trusting = await session.Client.PutAsJsonAsync($"/api/savedConnections/{id}", SavedBody("Checked", "mandatory", true, "dropped.example.com"))
                .ShouldBeAsync(HttpStatusCode.OK);
            var trustingJson = await trusting.JsonAsync();
            Assert.True(trustingJson.GetProperty("trustServerCertificate").GetBoolean());
            Assert.Equal(JsonValueKind.Null, trustingJson.GetProperty("hostNameInCertificate").ValueKind);
        }

        [Fact]
        public async Task A_saved_connection_without_the_fields_gets_the_default()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var created = await session.Client.PostAsJsonAsync("/api/savedConnections", SavedBody("Default")).ShouldBeAsync(HttpStatusCode.Created);

            var json = await created.JsonAsync();
            Assert.Equal("mandatory", json.GetProperty("encryption").GetString());
            Assert.True(json.GetProperty("trustServerCertificate").GetBoolean());
        }

        [Theory]
        [InlineData("verify-full")]
        [InlineData("prefer")]
        [InlineData("nonsense")]
        public async Task A_wrong_choice_is_refused_on_save_and_change(string mode)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var created = await session.Client.PostAsJsonAsync("/api/savedConnections", SavedBody("Existing")).ShouldBeAsync(HttpStatusCode.Created);
            var id = (await created.JsonAsync()).GetProperty("id").GetGuid();

            await session.Client.PostAsJsonAsync("/api/savedConnections", SavedBody("New", mode)).ShouldBeAsync(HttpStatusCode.BadRequest);
            await session.Client.PutAsJsonAsync($"/api/savedConnections/{id}", SavedBody("Existing", mode)).ShouldBeAsync(HttpStatusCode.BadRequest);
        }

        [Fact]
        public async Task A_remembered_password_is_not_used_with_a_weaker_choice_but_is_with_a_stronger_one()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var checkedSave = await session.Client.PostAsJsonAsync("/api/savedConnections",
                SavedBody("Checked", "mandatory", false, rememberPassword: true, password: SqlServerAppFixture.SaPassword)).ShouldBeAsync(HttpStatusCode.Created);
            var checkedId = (await checkedSave.JsonAsync()).GetProperty("id").GetGuid();
            var trustingSave = await session.Client.PostAsJsonAsync("/api/savedConnections",
                SavedBody("Trusting", rememberPassword: true, password: SqlServerAppFixture.SaPassword)).ShouldBeAsync(HttpStatusCode.Created);
            var trustingId = (await trustingSave.JsonAsync()).GetProperty("id").GetGuid();

            // Saved with the check on, asked for without it.
            var weaker = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody(password: "", savedConnectionId: checkedId))
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal("Password is required.", await weaker.ErrorMessageAsync());

            // Saved without it, asked for with it: the password is let through, and then the certificate is refused.
            var stronger = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody("mandatory", false, password: "", savedConnectionId: trustingId))
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("isn't from an authority this server trusts", await stronger.ErrorMessageAsync());

            // The same choice as saved works.
            await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", ConnectBody(password: "", savedConnectionId: trustingId)).ShouldBeAsync(HttpStatusCode.OK);
        }

        [Fact]
        public async Task A_weaker_change_forgets_the_remembered_password()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var created = await session.Client.PostAsJsonAsync("/api/savedConnections",
                SavedBody("Checked", "mandatory", false, rememberPassword: true, password: SqlServerAppFixture.SaPassword)).ShouldBeAsync(HttpStatusCode.Created);
            var id = (await created.JsonAsync()).GetProperty("id").GetGuid();

            var kept = await session.Client.PutAsJsonAsync($"/api/savedConnections/{id}", SavedBody("Checked", "strict", rememberPassword: true)).ShouldBeAsync(HttpStatusCode.OK);
            Assert.True((await kept.JsonAsync()).GetProperty("hasPassword").GetBoolean());

            var forgotten = await session.Client.PutAsJsonAsync($"/api/savedConnections/{id}", SavedBody("Checked", "mandatory", true, rememberPassword: true)).ShouldBeAsync(HttpStatusCode.OK);
            Assert.False((await forgotten.JsonAsync()).GetProperty("hasPassword").GetBoolean());
        }
    }
}
