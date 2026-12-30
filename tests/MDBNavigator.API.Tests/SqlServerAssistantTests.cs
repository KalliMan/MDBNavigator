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

        private async Task ExecuteAsync(string sql)
        {
            var (session, _, _) = await _app.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            var finished = (await SqlServerAppFixture.RunAsync(session, connectionId, sql, hub)).Finished;
            Assert.True(finished.GetProperty("status").GetString() == "Completed", finished.GetRawText());
        }

        [Fact]
        public async Task ExplainPlan_sends_the_columns_and_indexes_of_the_named_tables()
        {
            const string Drop = """
                DROP TABLE IF EXISTS dbo.plan_film, dbo.plan_part, dbo.plan_store;
                IF EXISTS (SELECT 1 FROM sys.partition_schemes WHERE name = 'plan_ps') DROP PARTITION SCHEME plan_ps;
                IF EXISTS (SELECT 1 FROM sys.partition_functions WHERE name = 'plan_pf') DROP PARTITION FUNCTION plan_pf;
                """;
            try
            {
                // plan_part: SQL Server adds the partition column d to IX_status, and it isn't one of its keys.
                await ExecuteAsync("""
                    CREATE TABLE dbo.plan_film (film_id int NOT NULL CONSTRAINT PK_plan_film PRIMARY KEY, title nvarchar(50) NOT NULL, len int, lang_id int);
                    CREATE INDEX IX_len ON dbo.plan_film (len DESC, title) INCLUDE (lang_id) WHERE title <> N'x';
                    CREATE UNIQUE INDEX UX_title ON dbo.plan_film (title);
                    CREATE INDEX IX_off ON dbo.plan_film (lang_id);
                    ALTER INDEX IX_off ON dbo.plan_film DISABLE;
                    GO
                    CREATE PARTITION FUNCTION plan_pf (date) AS RANGE RIGHT FOR VALUES ('2026-01-01');
                    GO
                    CREATE PARTITION SCHEME plan_ps AS PARTITION plan_pf ALL TO ([PRIMARY]);
                    GO
                    CREATE TABLE dbo.plan_part (d date NOT NULL, status int, note int) ON plan_ps (d);
                    CREATE INDEX IX_status ON dbo.plan_part (status) INCLUDE (note);
                    CREATE INDEX IX_status_d ON dbo.plan_part (status, d);
                    CREATE TABLE dbo.plan_store (a int, b int);
                    CREATE CLUSTERED COLUMNSTORE INDEX CCI_store ON dbo.plan_store;
                    """);

                await AskAsync(new
                {
                    database = SqlServerAppFixture.Database,
                    task = "ExplainPlan",
                    sql = "SELECT f.title FROM plan_film f JOIN plan_part p ON p.note = f.film_id",
                    plan = "SQL Server, estimated, not run\nClustered Index Scan plan_film.PK_plan_film\nColumnstore Index Scan plan_store.CCI_store"
                });

                var sent = Assert.Single(_app.Handler.Requests).UserMessage;
                Assert.StartsWith("""
                    Schema:
                    default schemas: dbo
                    table dbo.plan_film(film_id int, title nvarchar(50), len int, lang_id int)
                    table dbo.plan_part(d date, status int, note int)
                    table dbo.plan_store(a int, b int)

                    Indexes:
                    dbo.plan_film: primary key PK_plan_film using clustered (film_id); index IX_len (len DESC, title) include (lang_id) where ([title]<>N'x'); unique index UX_title (title)
                    dbo.plan_part: index IX_status (status) include (note); index IX_status_d (status, d)
                    dbo.plan_store: index CCI_store using clustered columnstore (a, b)

                    SQL:
                    SELECT f.title
                    """.ReplaceLineEndings("\n"), sent);
                Assert.Contains("\n\nPlan:\nSQL Server, estimated, not run\n", sent);
            }
            finally
            {
                await ExecuteAsync(Drop);
            }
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
