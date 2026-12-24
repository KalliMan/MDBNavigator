using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Workbench.Infrastructure.Assistant;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The AI assistant on a SQLite connection: what it sends. The network of the AI provider is a fake. The app with the assistant on is this
    // class's own, over the folder every SQLite test uses: AssistantAppFixture would start a PostgreSQL that nothing here needs.
    [Collection(SqliteCollection.Name)]
    public sealed class SqliteAssistantTests : IAsyncLifetime
    {
        private readonly FakeAssistantHandler _handler = new();
        private readonly ApiFactory _factory;

        public SqliteAssistantTests(SqliteAppFixture fixture) => _factory = new ApiFactory(new Dictionary<string, string>
        {
            ["Sqlite:Folder"] = fixture.Folder,
            ["Assistant:Providers:0:Name"] = "Primary",
            ["Assistant:Providers:0:BaseUrl"] = $"https://{FakeAssistantHandler.PrimaryHost}/v1",
            ["Assistant:Providers:0:Model"] = "m1",
            ["Assistant:Providers:0:ApiKey"] = "k1",
        }, services => services.AddHttpClient(OpenAiCompatibleAssistantClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _handler));

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            await _factory.DisposeAsync();
            // The pool still holds the app's own file open.
            SqliteConnection.ClearAllPools();
            File.Delete(_factory.AppDbPath);
        }

        private async Task<(string System, string User, JsonElement Answer)> AskAsync(object body)
        {
            using var client = await SqliteAppFixture.NewUserAsync(_factory);
            var id = await SqliteAppFixture.ConnectAsync(client);
            var answer = await (await client.PostAsJsonAsync($"/api/assistant/{id}", body).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            var sent = Assert.Single(_handler.Requests);
            return (sent.Body.GetProperty("messages")[0].GetProperty("content").GetString() ?? "", sent.UserMessage, answer);
        }

        [Fact]
        public async Task Write_sends_the_names_in_SQLites_words_and_no_data()
        {
            _handler.Answer(FakeAssistantHandler.PrimaryHost, "```sql\nselect \"line\" from \"order line\" limit 10;\n```\nTen lines.");

            var (system, user, answer) = await AskAsync(new { database = SqliteAppFixture.Database, task = "Write", question = "ten lines" });

            Assert.Equal("select \"line\" from \"order line\" limit 10;", answer.GetProperty("sql").GetString());
            Assert.Matches(@"The database is a SQLite 3\.\d+ file; write SQL for SQLite 3\.\d+\.", system);
            Assert.Contains("The file is read-only here", system);
            // Names and types only: the address is a value of the table. No file or folder of the server either.
            Assert.Equal("""
                Schema:
                schema: main
                table main.customer(id INTEGER, email varchar(200), note)
                view main.customer_view(id INTEGER, email varchar(200))
                table main.order line(order_id INT, line INT, customer_id INT, price numeric(10,2))

                Request:
                ten lines
                """, user, ignoreLineEndingDifferences: true);
        }

        [Fact]
        public async Task Fix_sends_SQLites_error()
        {
            var (system, user, _) = await AskAsync(new
            {
                database = SqliteAppFixture.Database,
                task = "Fix",
                sql = "select emal from customer",
                error = "no such column: emal"
            });

            Assert.Matches(@"failed with the SQLite 3\.\d+ error shown", system);
            Assert.Contains("no such column: emal", user);
        }
    }
}
