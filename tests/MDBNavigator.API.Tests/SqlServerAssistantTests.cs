using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The AI assistant on a SQL Server connection: what it sends. The network of the AI providers is a fake, and the app
    // with the assistant on is this class's own; the SQL Server is the one every SQL Server test uses.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerAssistantTests : IClassFixture<AssistantAppFixture>
    {
        private readonly SqlServerAppFixture _fixture;
        private readonly AssistantAppFixture _app;

        public SqlServerAssistantTests(SqlServerAppFixture fixture, AssistantAppFixture app)
        {
            _fixture = fixture;
            _app = app;
            _app.Handler.Reset();
        }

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
        public async Task Write_sends_the_schema_in_SQL_Servers_words_and_no_data()
        {
            _app.Handler.Answer(FakeAssistantHandler.PrimaryHost, "```sql\nSELECT TOP (10) [id] FROM dbo.smoke_items;\n```\nTen items.");

            var answer = await AskAsync(new { database = SqlServerAppFixture.Database, task = "Write", question = "ten items" });

            Assert.Equal("SELECT TOP (10) [id] FROM dbo.smoke_items;", answer.GetProperty("sql").GetString());
            var sent = Assert.Single(_app.Handler.Requests);
            Assert.Contains("The database is Microsoft SQL Server; write T-SQL.", SystemMessage(sent));
            Assert.Contains("with square brackets", SystemMessage(sent));
            Assert.StartsWith("Schema:\ndefault schemas: dbo\n", sent.UserMessage);
            Assert.Contains("table dbo.smoke_items(id int, name nvarchar(50), note nvarchar(max))", sent.UserMessage);
            Assert.Contains("view dbo.smoke_items_view(id int, name nvarchar(50))", sent.UserMessage);
            Assert.DoesNotContain("search_path", sent.UserMessage);
            // Names and types only: 'two' is in the sample data. Procedures and functions are not sent either.
            Assert.DoesNotContain("two", sent.UserMessage);
            Assert.DoesNotContain("smoke_noop", sent.UserMessage);
        }

        [Fact]
        public async Task Fix_sends_SQL_Servers_error()
        {
            await AskAsync(new
            {
                database = SqlServerAppFixture.Database,
                task = "Fix",
                sql = "select nam from smoke_items",
                error = "Invalid column name 'nam'."
            });

            var sent = Assert.Single(_app.Handler.Requests);
            Assert.Contains("failed with the SQL Server error shown", SystemMessage(sent));
            Assert.Contains("Invalid column name 'nam'.", sent.UserMessage);
        }
    }
}
