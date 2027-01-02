using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The AI assistant on an Oracle connection: what it sends; mirrors MySqlAssistantTests. The network of the AI providers is a fake, and the
    // app with the assistant on is this class's own; the server is the one every Oracle test uses. Written once, run against Oracle Free and XE.
    public abstract class OracleAssistantTests
    {
        private readonly OracleServerFixture _fixture;
        private readonly AssistantAppFixture _app;

        protected OracleAssistantTests(OracleServerFixture fixture, AssistantAppFixture app)
        {
            _fixture = fixture;
            _app = app;
            _app.Handler.Reset();
        }

        protected abstract string Product { get; }

        // What the version doesn't have, for the prompt.
        protected abstract bool HasNotes { get; }

        private async Task<JsonElement> AskAsync(object body, object? connectBody = null)
        {
            var (session, _, _) = await _app.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, connectBody);
            return await (await session.Client.PostAsJsonAsync($"/api/assistant/{connectionId}", body).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
        }

        private static string SystemMessage(AssistantRequestRecord sent)
            => sent.Body.GetProperty("messages")[0].GetProperty("content").GetString() ?? "";

        [Fact]
        public async Task Write_names_the_server_and_its_version_and_sends_the_schema_without_data()
        {
            _app.Handler.Answer(FakeAssistantHandler.PrimaryHost, "```sql\nSELECT ID FROM SMOKE_ITEMS FETCH FIRST 10 ROWS ONLY;\n```\nTen items.");

            var answer = await AskAsync(new { database = "SMOKE", task = "Write", question = "ten items" });

            Assert.Equal("SELECT ID FROM SMOKE_ITEMS FETCH FIRST 10 ROWS ONLY;", answer.GetProperty("sql").GetString());
            var sent = Assert.Single(_app.Handler.Requests);
            Assert.Contains($"The database is {Product}; write SQL or PL/SQL for {Product}. ", SystemMessage(sent));
            Assert.Equal(HasNotes, SystemMessage(sent).Contains("This version has no BOOLEAN columns", StringComparison.Ordinal));
            Assert.StartsWith("Schema:\nschema: SMOKE\n", sent.UserMessage);
            Assert.Contains("table SMOKE.SMOKE_ITEMS(ID NUMBER(10), NAME VARCHAR2(50 CHAR), NOTE CLOB)", sent.UserMessage);
            Assert.Contains("view SMOKE.SMOKE_ITEMS_VIEW(ID NUMBER(10), NAME VARCHAR2(50 CHAR))", sent.UserMessage);
            // Procedures, functions and packages are not sent.
            Assert.DoesNotContain("SMOKE_NOOP", sent.UserMessage);
            Assert.DoesNotContain("SMOKE_PACK", sent.UserMessage);
        }

        [Fact]
        public async Task ExplainPlan_sends_the_columns_and_indexes_of_the_named_tables()
        {
            await _fixture.RunAsSystemAsync("""
                create table schema_runner.plan_film (film_id number(10) constraint pk_plan primary key, title varchar2(50), len number, lang_id number, "Größe" number);
                create index schema_runner.ix_len on schema_runner.plan_film (len desc, title);
                create index schema_runner.ix_lower on schema_runner.plan_film (lower(title), "Größe" desc);
                create unique index schema_runner.ix_title on schema_runner.plan_film (title, lang_id);
                -- Somebody else's, on the same table and with the same name.
                create index smoke.ix_title on schema_runner.plan_film (len);
                create index schema_runner.ix_off on schema_runner.plan_film (lang_id) invisible;
                create index schema_runner.ix_dead on schema_runner.plan_film (lang_id, len) unusable;
                create table schema_runner.plan_other (a number);
                """);
            try
            {
                await AskAsync(new
                {
                    database = OracleServerFixture.RunnerSchema,
                    task = "ExplainPlan",
                    sql = "select title from plan_film, plan_other where lang_id = 3",
                    plan = "TABLE ACCESS FULL PLAN_FILM | rows 5"
                }, _fixture.ConnectBody(OracleServerFixture.RunnerUser, OracleServerFixture.UserPassword));

                var sent = Assert.Single(_app.Handler.Requests).UserMessage;
                Assert.Contains("table SCHEMA_RUNNER.PLAN_FILM(FILM_ID NUMBER(10), ", sent);
                Assert.DoesNotContain("RUN_ROWS", sent);
                var indexes = sent.Split("\n\nIndexes:\n")[1].Split("\n\nSQL:\n")[0].Split('\n');
                Assert.Equal(
                    ["SCHEMA_RUNNER.PLAN_FILM: primary key PK_PLAN (FILM_ID); index IX_LEN (LEN DESC, TITLE); index IX_LOWER (LOWER(\"TITLE\"), Größe DESC); "
                        + "unique index IX_TITLE (TITLE, LANG_ID); index SMOKE.IX_TITLE (LEN)", "SCHEMA_RUNNER.PLAN_OTHER: no indexes"],
                    indexes);
            }
            finally
            {
                await _fixture.RunAsSystemAsync("drop table schema_runner.plan_film purge;\ndrop table schema_runner.plan_other purge;");
            }
        }

        [Fact]
        public async Task Fix_names_the_servers_error()
        {
            await AskAsync(new { database = "SMOKE", task = "Fix", sql = "select nam from smoke_items", error = "ORA-00904: \"NAM\": invalid identifier" });

            var sent = Assert.Single(_app.Handler.Requests);
            Assert.Contains($"failed with the {Product} error shown", SystemMessage(sent));
            Assert.Contains("ORA-00904", sent.UserMessage);
        }

        // The prompt says what the version doesn't have; this is whether that is so.
        [Theory]
        [InlineData("select 1 a")]
        [InlineData("select x.a from (values (1), (2)) x (a)")]
        [InlineData("select 1 from sys.dual where true")]
        [InlineData("select cast(1 as boolean) from sys.dual")]
        [InlineData("drop table if exists no_such_table")]
        public async Task What_the_prompt_says_of_the_version_is_true(string sql)
        {
            var isKnown = await Record.ExceptionAsync(() => _fixture.ScalarAsync(sql)) is null;

            Assert.Equal(HasNotes, !isKnown);
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleAssistantTestsOnFree : OracleAssistantTests, IClassFixture<AssistantAppFixture>
    {
        public OracleAssistantTestsOnFree(OracleFreeAppFixture fixture, AssistantAppFixture app) : base(fixture, app)
        {
        }

        protected override string Product => "Oracle Database 23";
        protected override bool HasNotes => false;
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleAssistantTestsOnXe : OracleAssistantTests, IClassFixture<AssistantAppFixture>
    {
        public OracleAssistantTestsOnXe(OracleXeAppFixture fixture, AssistantAppFixture app) : base(fixture, app)
        {
        }

        protected override string Product => "Oracle Database 21";
        protected override bool HasNotes => true;
    }
}
