using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Workbench.Infrastructure.Assistant;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using static MDBNavigator.API.Tests.Infrastructure.ConversionCalls;

namespace MDBNavigator.API.Tests
{
    // Convert to… between a SQLite file and PostgreSQL. The app is this class's own, over the folder every SQLite test uses, with the
    // AI service a fake; the PostgreSQL is AssistantAppFixture's.
    [Collection(SqliteCollection.Name)]
    public sealed class SqliteObjectConversionTests : IClassFixture<AssistantAppFixture>, IAsyncLifetime
    {
        private readonly FakeAssistantHandler _handler = new();
        private readonly ApiFactory _factory;
        private readonly AssistantAppFixture _postgres;

        public SqliteObjectConversionTests(SqliteAppFixture fixture, AssistantAppFixture postgres)
        {
            _postgres = postgres;
            _factory = new ApiFactory(new Dictionary<string, string>
            {
                ["Sqlite:Folder"] = fixture.Folder,
                ["Assistant:Providers:0:Name"] = "Primary",
                ["Assistant:Providers:0:BaseUrl"] = $"https://{FakeAssistantHandler.PrimaryHost}/v1",
                ["Assistant:Providers:0:Model"] = "m1",
            }, services => services.AddHttpClient(OpenAiCompatibleAssistantClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _handler));
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            await _factory.DisposeAsync();
            // The pool still holds the app's own file open.
            SqliteConnection.ClearAllPools();
            File.Delete(_factory.AppDbPath);
        }

        [Fact]
        public async Task A_view_goes_both_ways_and_a_read_only_file_is_only_scripted()
        {
            using var client = await SqliteAppFixture.NewUserAsync(_factory);
            var file = await SqliteAppFixture.ConnectAsync(client);
            var connected = await (await client.PostAsJsonAsync("/api/databaseConnection/connect", _postgres.ConnectBody()).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var pg = connected.GetProperty("connectionId").GetString()!;
            var sqlite = new Place(file, SqliteAppFixture.Database, "main", "customer_view");
            var postgres = new Place(pg, AppFixture.Database, "public", "from_sqlite");

            Answer(_handler, "CREATE VIEW v AS SELECT id, name FROM smoke_items");
            var toPg = await PostAsync(client, "convert", Body(sqlite, postgres, "View"));
            Assert.Equal("CREATE VIEW \"public\".\"from_sqlite\" AS SELECT id, name FROM smoke_items", toPg.Text("statement"));
            Assert.Contains("create view customer_view as select id, email from customer", _handler.Requests[^1].UserMessage, StringComparison.OrdinalIgnoreCase);

            var back = postgres with { Name = "smoke_items_view" };
            var toFile = await PostAsync(client, "convert", Body(back, sqlite with { Name = "from_pg" }, "View"));
            Assert.Equal("", toFile.Text("statement"));
            Assert.Equal("The SQLite files can only be read on this server.", toFile.Text("whyNotCreate"));
            Assert.EndsWith("CREATE VIEW \"from_pg\" AS SELECT id, name FROM smoke_items;", toFile.Text("script"));

            var taken = await PostAsync(client, "check", Body(back, sqlite with { Name = "CUSTOMER" }, "View"));
            Assert.Equal("table", taken.Text("existingKind"));
            Assert.Contains("is not replaced", taken.Text("whyNotReplace"));
            var routine = await PostAsync(client, "check", Body(postgres with { Name = "smoke_noop" }, sqlite with { Name = "p" }, "Procedure"));
            Assert.Equal("SQLite has no procedures or functions.", routine.Text("problem"));
        }

        [Fact]
        public async Task Create_makes_and_replaces_a_view_where_files_may_be_changed()
        {
            await using var app = await SqliteCopyApp.StartAsync(setup: "create table t (id int); insert into t values (7)");
            var view = new Place(app.Sqlite.ConnectionId, app.Sqlite.Database, app.Sqlite.Schema, "made");

            (await CreateAsync(app.Client, view, "View", "CREATE VIEW v AS SELECT id FROM t")).ShouldBeCreated();
            (await CreateAsync(app.Client, view, "View", "CREATE VIEW v AS SELECT id + 1 AS other FROM t", replace: true)).ShouldBeCreated();
            Assert.Equal("8", app.Ask("select other from made"));

            (await CreateAsync(app.Client, view, "View", "CREATE VIEW v AS SELECT FROM WHERE", replace: true)).ShouldHaveFailed("syntax error");
            (await CreateAsync(app.Client, view, "View", "CREATE VIEW v AS SELECT 1")).ShouldHaveFailed("already exists");
            Assert.Equal("8", app.Ask("select other from made"));
            await app.Client.PostAsJsonAsync("/api/objectConversion/create", CreateBody(view with { Name = "two" }, "View", "CREATE VIEW v AS SELECT 1; DROP TABLE t"))
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal("t", app.Tables());
        }

        [Fact]
        public async Task Create_says_that_a_file_is_read_only()
        {
            using var client = await SqliteAppFixture.NewUserAsync(_factory);
            var file = new Place(await SqliteAppFixture.ConnectAsync(client), SqliteAppFixture.Database, "main", "made");

            (await CreateAsync(client, file, "View", "CREATE VIEW v AS SELECT 1")).ShouldHaveFailed("The SQLite files can only be read on this server.");
        }
    }
}
