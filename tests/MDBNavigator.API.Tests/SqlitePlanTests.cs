using MDBNavigator.API.Tests.Infrastructure;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The plan option of a run on a SQLite file, through the API and the hub. What can be explained, and the steps themselves, are in the
    // provider's unit tests (SqliteExplainTests).
    [Collection(SqliteCollection.Name)]
    public class SqlitePlanTests
    {
        private readonly SqliteAppFixture _fixture;

        public SqlitePlanTests(SqliteAppFixture fixture) => _fixture = fixture;

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();
        private static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        [Fact]
        public async Task Explain_sends_the_steps_as_one_value()
        {
            var run = await SqliteAppFixture.RunAsync(_fixture.Factory, "select * from customer where email > 'a' order by note;", plan: "Estimate");

            Assert.Equal("Completed", Status(run));
            Assert.Single(run.Statements);
            var batch = Assert.Single(run.Batches);
            var field = Assert.Single(batch.GetProperty("fields").EnumerateArray());
            Assert.Equal(("QUERY PLAN", "sqlite-json"), (field.GetProperty("fieldName").GetString(), field.GetProperty("dataTypeName").GetString()));
            Assert.Equal("""[{"id":1,"parent":0,"detail":"SEARCH customer USING INDEX sqlite_autoindex_customer_1 (email>?)"},{"id":2,"parent":0,"detail":"USE TEMP B-TREE FOR ORDER BY"}]""",
                batch.GetProperty("rows")[0][0].GetString());
        }

        // The file is only read, and a plan doesn't try to write.
        [Fact]
        public async Task Explain_takes_a_change()
        {
            var run = await SqliteAppFixture.RunAsync(_fixture.Factory, "delete from customer where id = 1", plan: "Estimate");

            Assert.Equal("Completed", Status(run));
        }

        [Fact]
        public async Task Explain_analyze_is_refused()
        {
            var run = await SqliteAppFixture.RunAsync(_fixture.Factory, "select 1", plan: "Analyze");

            Assert.Equal(("Failed", "SQLite has no Explain Analyze: it can't measure a statement's steps. Use Explain, which shows the steps without running the statement."),
                (Status(run), Error(run)));
            Assert.Empty(run.Statements);
            Assert.Empty(run.Batches);
        }

        [Fact]
        public async Task An_error_is_marked_in_the_script()
        {
            const string script = "-- é😀\r\nselect * frm customer";
            var run = await SqliteAppFixture.RunAsync(_fixture.Factory, script, plan: "Estimate");

            Assert.Equal(("Failed", "near \"frm\": syntax error"), (Status(run), Error(run)));
            Assert.Equal(script.IndexOf("frm", StringComparison.Ordinal), run.Finished.GetProperty("errorOffset").GetInt32());

            var several = await SqliteAppFixture.RunAsync(_fixture.Factory, "select 1; select 2", plan: "Estimate");
            Assert.Equal(("Failed", "Explain works on one statement at a time. Select the statement you want to explain."), (Status(several), Error(several)));
            Assert.Equal(JsonValueKind.Null, several.Finished.GetProperty("errorOffset").ValueKind);
        }
    }
}
