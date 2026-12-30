using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.MySql;
using MySqlConnector;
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
        public async Task ExplainPlan_sends_the_columns_and_indexes_of_the_named_tables()
        {
            // An index that no query can use has another word on each server. Only MySQL has indexes on an expression, and doesn't show it here.
            var own = _fixture.IsMariaDb ? "CREATE INDEX IX_off ON plan_film (lang_id) IGNORED;"
                : "CREATE INDEX IX_off ON plan_film (lang_id) INVISIBLE; CREATE INDEX IX_lower ON plan_film ((lower(title)));";
            try
            {
                // Two tables whose names differ only in case: MariaDB compares them as one here.
                await _fixture.RunScriptAsync($"""
                    CREATE TABLE plan_film (film_id int NOT NULL PRIMARY KEY, title varchar(50) NOT NULL, len int, lang_id int,
                        UNIQUE KEY UX_title (title), KEY IX_len (len DESC, title(10)), FULLTEXT KEY IX_text (title));
                    CREATE TABLE Plan_Film (id int);
                    {own}
                    """);

                await AskAsync(new
                {
                    database = MySqlServerFixture.Database,
                    task = "ExplainPlan",
                    sql = "SELECT title FROM plan_film WHERE lang_id = 3",
                    plan = "Table scan on plan_film | rows 5"
                });

                var sent = Assert.Single(_app.Handler.Requests).UserMessage;
                Assert.Contains("table smoke.plan_film(film_id int", sent);
                Assert.DoesNotContain("smoke_items", sent);
                var indexes = sent.Split("\n\nIndexes:\n")[1].Split("\n\nSQL:\n")[0].Split('\n');
                Assert.Equal(["smoke.Plan_Film: no indexes",
                    "smoke.plan_film: primary key PRIMARY (film_id); index IX_len (len DESC, title(10)); "
                        + (_fixture.IsMariaDb ? "" : "index IX_lower ((expression)); ") + "index IX_text using fulltext (title); unique index UX_title (title)"],
                    indexes.Order(StringComparer.Ordinal));
                Assert.EndsWith("\n\nSQL:\nSELECT title FROM plan_film WHERE lang_id = 3\n\nPlan:\nTable scan on plan_film | rows 5", sent);
            }
            finally
            {
                await _fixture.RunScriptAsync("DROP TABLE IF EXISTS plan_film; DROP TABLE IF EXISTS Plan_Film;");
            }
        }

        // MariaDB compares the names in information_schema without case, and makes of two such names in a list only the first one.
        [Theory]
        [InlineData("case_film", "Case_Film")]
        [InlineData("Case_Film", "case_film")]
        public async Task Tables_whose_names_differ_only_in_case_each_keep_their_indexes(string first, string second)
        {
            try
            {
                await _fixture.RunScriptAsync("CREATE TABLE case_film (a int, KEY IX_small (a)); CREATE TABLE Case_Film (a int, KEY IX_capital (a));");
                await using var connection = new MySqlConnection(new MySqlConnectionStringBuilder
                {
                    Server = _fixture.Host, Port = (uint)_fixture.Port, Database = MySqlServerFixture.Database,
                    UserID = MySqlServerFixture.RootUser, Password = MySqlServerFixture.RootPassword, Pooling = false
                }.ConnectionString);
                await connection.OpenAsync();
                var reader = new MySqlSchemaReader(connection, MySqlServerInfo.Parse(connection.ServerVersion));

                var both = await reader.GetIndexKeys([first, second]);
                var one = await reader.GetIndexKeys([first]);

                Assert.Equal(["Case_Film.IX_capital", "case_film.IX_small"], both.Select(key => $"{key.Table}.{key.Name}").Order(StringComparer.Ordinal));
                Assert.Equal(first, Assert.Single(one).Table);
            }
            finally
            {
                await _fixture.RunScriptAsync("DROP TABLE IF EXISTS case_film; DROP TABLE IF EXISTS Case_Film;");
            }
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
