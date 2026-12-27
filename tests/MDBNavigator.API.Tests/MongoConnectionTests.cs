using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests
{
    // Connecting to MongoDB and FerretDB; mirrors MySqlConnectionTests. Written once, run against both servers.
    public abstract class MongoConnectionTests
    {
        private readonly MongoServerFixture _fixture;

        protected MongoConnectionTests(MongoServerFixture fixture) => _fixture = fixture;

        // The message of a connect that fails.
        private protected async Task<string> RefusedMessageAsync(object body)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", body).ShouldBeAsync(HttpStatusCode.BadRequest);
            return await response.ErrorMessageAsync();
        }

        [Fact]
        public async Task Connect_returns_the_connection_with_its_features()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var connection = await (await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

            Assert.False(string.IsNullOrEmpty(connection.GetProperty("connectionId").GetString()));
            Assert.Equal("MongoDB", connection.GetProperty("serverType").GetString());
            Assert.Equal("prefer", connection.GetProperty("encryption").GetString());
            Assert.Equal(["RunQueries", "Scripts", "Autocomplete", "Assistant"], connection.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()));
        }

        [Fact]
        public async Task A_wrong_password_fails_the_connect_without_showing_it()
        {
            var message = await RefusedMessageAsync(_fixture.ConnectBody(password: "wrong-password-1"));

            Assert.Equal("Connection failed: Sign-in failed: wrong user name or password. The user was looked up in the database \"admin\"; for a user of another "
                + "database, put its name into the Database field.", message);
        }

        [Fact]
        public async Task A_server_with_users_refuses_a_connect_without_one()
            => Assert.Equal("Connection failed: This server asks for a user name and a password.", await RefusedMessageAsync(_fixture.ConnectBody("", "")));

        [Theory]
        [InlineData("", "secret", "A password needs a user name.")]
        [InlineData("root", "", "Password is required.")]
        public async Task A_user_and_a_password_come_together(string userName, string password, string expected)
            => Assert.Contains(expected, await RefusedMessageAsync(_fixture.ConnectBody(userName, password)));

        [Fact]
        public async Task A_port_nobody_listens_on_is_named_with_the_host()
        {
            using var taken = new TcpListener(IPAddress.Loopback, 0);
            taken.Start();
            var port = ((IPEndPoint)taken.LocalEndpoint).Port;
            taken.Stop();

            var message = await RefusedMessageAsync(_fixture.ConnectBody(serverName: "127.0.0.1", port: port));

            Assert.StartsWith($"Connection failed: Failed to connect to 127.0.0.1:{port} (", message);
        }

        // The app's own PostgreSQL. It closes a connection that starts like this, with and without TLS.
        [Fact]
        public async Task Another_kind_of_server_is_told_from_a_MongoDB()
            => Assert.StartsWith("Connection failed: The server doesn't answer as a MongoDB server does.",
                await RefusedMessageAsync(_fixture.ConnectBody(serverName: _fixture.App.PgHost, port: _fixture.App.PgPort)));

        [Fact]
        public async Task Reconnect_keeps_the_connection_id_and_checks_the_same()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", _fixture.ConnectBody())
                .ShouldBeAsync(HttpStatusCode.OK);
            Assert.Equal(connectionId, (await response.JsonAsync()).GetProperty("connectionId").GetString());

            // Reconnect has no validator.
            var refused = await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", _fixture.ConnectBody("", "secret"))
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal("Reconnection failed: A password needs a user name.", await refused.ErrorMessageAsync());
        }

        [Fact]
        public async Task Disconnect_forgets_the_connection()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            await session.Client.PostAsync($"/api/databaseConnection/disconnect/{connectionId}", content: null).ShouldBeAsync(HttpStatusCode.OK);

            var response = await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database=smoke").ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("Not Connected", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task What_is_not_built_says_so()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.GetAsync($"/api/databaseSchema/diagram/{connectionId}?database=smoke").ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Equal("Not available for MongoDB.", await response.ErrorMessageAsync());
        }

        [Fact]
        public async Task A_connection_without_a_user_can_be_saved_but_no_password_with_it()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            object Body(string name, string? password) => new
            {
                name, serverType = "MongoDB", serverName = _fixture.Host, port = _fixture.Port, databaseName = (string?)null, userName = "",
                rememberPassword = false, password
            };

            var saved = await (await session.Client.PostAsJsonAsync("/api/savedConnections", Body("No user", null)).ShouldBeAsync(HttpStatusCode.Created)).JsonAsync();
            Assert.Equal("", saved.GetProperty("userName").GetString());
            Assert.Equal("MongoDB", saved.GetProperty("serverType").GetString());

            var refused = await session.Client.PostAsJsonAsync("/api/savedConnections", Body("With password", "secret")).ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("A password needs a user name.", await refused.Content.ReadAsStringAsync());
        }
    }

    [Collection(MongoCollection.Name)]
    public sealed class MongoConnectionTestsOnMongoDb : MongoConnectionTests
    {
        private readonly MongoAppFixture _fixture;

        public MongoConnectionTestsOnMongoDb(MongoAppFixture fixture) : base(fixture) => _fixture = fixture;

        // MongoDB only: FerretDB looks a user up by the name alone.
        [Fact]
        public async Task The_Database_field_says_where_the_user_is_looked_up()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            await _fixture.ConnectAsync(session, _fixture.ConnectBody(MongoAppFixture.OwnUser, MongoAppFixture.UserPassword, databaseName: "smoke"));

            Assert.Contains("looked up in the database \"admin\";", await RefusedMessageAsync(_fixture.ConnectBody(MongoAppFixture.OwnUser, MongoAppFixture.UserPassword)));
            Assert.EndsWith("The user was looked up in the database \"smoke\", from the Database field; for a user of \"admin\", leave the field empty.",
                await RefusedMessageAsync(_fixture.ConnectBody(databaseName: "smoke")));
        }

        // Only this fixture's MongoDB speaks TLS.
        [Fact]
        public async Task Require_connects_with_a_certificate_nobody_signed()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            await _fixture.ConnectAsync(session, _fixture.ConnectBody(encryption: "require"));
        }

        [Fact]
        public async Task Verify_full_refuses_a_certificate_no_authority_signed()
        {
            var message = await RefusedMessageAsync(_fixture.ConnectBody(encryption: "verify-full"));

            Assert.StartsWith("Connection failed: The server's certificate isn't", message);
            Assert.EndsWith("To connect without the check, set SSL mode to \"require\".", message);
        }
    }

    [Collection(FerretDbCollection.Name)]
    public sealed class MongoConnectionTestsOnFerretDb : MongoConnectionTests
    {
        private readonly FerretDbAppFixture _fixture;

        public MongoConnectionTestsOnFerretDb(FerretDbAppFixture fixture) : base(fixture) => _fixture = fixture;

        // This one says nothing at all when a connection starts with TLS. Prefer goes on without it (every other fact here).
        [Theory]
        [InlineData("require")]
        [InlineData("verify-full")]
        public async Task A_server_without_TLS_is_refused_where_TLS_is_asked_for(string encryption)
            => Assert.Equal("Connection failed: The server doesn't offer an encrypted connection, or it failed. To connect to a server without encryption, set SSL mode "
                + "to \"prefer\".", await RefusedMessageAsync(_fixture.ConnectBody(encryption: encryption)));
    }
}
