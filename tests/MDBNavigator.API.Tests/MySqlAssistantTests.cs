using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The AI assistant on a MySQL or MariaDB connection: what it sends; mirrors SqlServerAssistantTests. The network of the AI
    // providers is a fake, and the app with the assistant on is this class's own; the server is the one every MySQL or MariaDB
    // test uses. Written once, run against both servers.
    public abstract class MySqlAssistantTests
    {
        private readonly MySqlServerFixture _fixture;
        private readonly AssistantAppFixture _app;

        protected MySqlAssistantTests(MySqlServerFixture fixture, AssistantAppFixture app)
        {
            _fixture = fixture;
            _app = app;
            _app.Handler.Reset();
        }

        // The containers' images: mysql:8.4 and mariadb:11.8.
        private string Product => _fixture.IsMariaDb ? "MariaDB 11.8" : "MySQL 8.4";

        private async Task<JsonElement> AskAsync(object body)
        {
            var (session, _, _) = await _app.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            return await (await session.Client.PostAsJsonAsync($"/api/assistant/{connectionId}", body).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
        }

        private static string SystemMessage(AssistantRequestRecord sent)
            => sent.Body.GetProperty("messages")[0].GetProperty("content").GetString() ?? "";

        [Fact]
        public async Task Write_names_the_server_and_its_version_and_sends_the_schema_without_data()
        {
            _app.Handler.Answer(FakeAssistantHandler.PrimaryHost, "```sql\nSELECT `id` FROM smoke_items LIMIT 10;\n```\nTen items.");

            var answer = await AskAsync(new { database = MySqlServerFixture.Database, task = "Write", question = "ten items" });

            Assert.Equal("SELECT `id` FROM smoke_items LIMIT 10;", answer.GetProperty("sql").GetString());
            var sent = Assert.Single(_app.Handler.Requests);
            Assert.Contains($"The database is {Product}; write SQL for {Product}.", SystemMessage(sent));
            Assert.Contains("with backticks", SystemMessage(sent));
            Assert.StartsWith("Schema:\ndatabase: smoke\n", sent.UserMessage);
            Assert.Contains("table smoke.smoke_items(id int", sent.UserMessage);
            Assert.Contains("view smoke.smoke_items_view(id int", sent.UserMessage);
            Assert.DoesNotContain("search_path", sent.UserMessage);
            // Names and types only: 'two' is in the sample data. Procedures and functions are not sent either.
            Assert.DoesNotContain("two", sent.UserMessage);
            Assert.DoesNotContain("smoke_noop", sent.UserMessage);
        }

        [Fact]
        public async Task Fix_names_the_servers_error()
        {
            await AskAsync(new
            {
                database = MySqlServerFixture.Database,
                task = "Fix",
                sql = "select nam from smoke_items",
                error = "Unknown column 'nam' in 'field list'"
            });

            var sent = Assert.Single(_app.Handler.Requests);
            Assert.Contains($"failed with the {Product} error shown", SystemMessage(sent));
            Assert.Contains("Unknown column 'nam' in 'field list'", sent.UserMessage);
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlAssistantTestsOnMySql : MySqlAssistantTests, IClassFixture<AssistantAppFixture>
    {
        public MySqlAssistantTestsOnMySql(MySqlAppFixture fixture, AssistantAppFixture app) : base(fixture, app)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlAssistantTestsOnMariaDb : MySqlAssistantTests, IClassFixture<AssistantAppFixture>
    {
        public MySqlAssistantTestsOnMariaDb(MariaDbAppFixture fixture, AssistantAppFixture app) : base(fixture, app)
        {
        }
    }
}
