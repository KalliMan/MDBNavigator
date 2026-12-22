using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.MySql.Tests
{
    // What Explain and Explain Analyze take, and what is sent for them (plan 2.10h, decisions 3 to 9).
    public class MySqlExplainTests
    {
        private static readonly MySqlServerInfo MySql84 = new(false, new Version(8, 4, 13));
        private static readonly MySqlServerInfo MariaDb = new(true, new Version(11, 8, 10));

        private static MySqlExplain.Request Check(string script, bool analyze = false, MySqlServerInfo? server = null)
        {
            server ??= MySql84;
            var rules = new MySqlScriptRules(BackslashEscapes: true, AnsiQuotes: false, IsMariaDb: server.IsMariaDb);
            return MySqlExplain.Check(MySqlScriptSplitter.Split(script, rules), analyze, server);
        }

        private static string Refusal(string script, bool analyze = false, MySqlServerInfo? server = null)
            => Assert.Throws<InvalidScriptException>(() => Check(script, analyze, server)).Message;

        [Theory]
        [InlineData("")]
        [InlineData("  -- only a comment\n")]
        [InlineData("/* nothing */ ;")]
        public void Nothing_to_explain_is_refused(string script)
            => Assert.Equal(MySqlExplain.NoStatementMessage, Refusal(script));

        [Theory]
        [InlineData("select 1; select 2")]
        // Under another delimiter one statement can hold several, which the server would all run.
        [InlineData("delimiter $$\nselect 1; select 2$$")]
        public void Several_statements_are_refused(string script)
            => Assert.Equal(MySqlExplain.SeveralStatementsMessage, Refusal(script));

        [Theory]
        [InlineData("select /*!50000 1 */")]
        [InlineData("/*! delete from t */ select 1")]
        public void An_executable_comment_is_refused(string script)
            => Assert.Equal(MySqlExplain.ExecutableCommentMessage, Refusal(script));

        [Theory]
        [InlineData("explain select 1")]
        [InlineData("EXPLAIN FORMAT=JSON select 1")]
        [InlineData("describe t")]
        [InlineData("desc select 1")]
        public void An_explain_is_refused(string script)
            => Assert.Equal(MySqlExplain.AlreadyExplainMessage, Refusal(script));

        [Theory]
        [InlineData("call p()")]
        [InlineData("do sleep(1)")]
        [InlineData("set @a = 1")]
        [InlineData("show tables")]
        [InlineData("create table t (a int)")]
        [InlineData("load data infile 'x' into table t")]
        [InlineData("analyze table t")]
        [InlineData("handler t read first")]
        public void Other_statements_are_refused(string script)
            => Assert.Equal(MySqlExplain.NotExplainableMessage, Refusal(script));

        [Theory]
        [InlineData("insert into t values (1)")]
        [InlineData("insert into t select * from u")]
        [InlineData("update t set a = 1")]
        [InlineData("delete from t")]
        [InlineData("replace into t values (1)")]
        public void Explain_Analyze_refuses_a_change(string script)
        {
            Assert.Equal(MySqlExplain.NotForAnalyzeMessage, Refusal(script, analyze: true));
            Assert.Equal(MySqlExplain.NotForAnalyzeMessage, Refusal(script, analyze: true, MariaDb));
        }

        [Theory]
        [InlineData("select * from t into outfile '/tmp/x'")]
        [InlineData("select a from t limit 1 into dumpfile '/tmp/x'")]
        [InlineData("SELECT * INTO OUTFILE '/tmp/x' FROM t")]
        public void Explain_Analyze_refuses_a_query_that_writes_a_file(string script)
        {
            Assert.Equal(MySqlExplain.WritesFileMessage, Refusal(script, analyze: true, MariaDb));
            Check(script);
        }

        [Fact]
        public void Explain_Analyze_takes_a_query_into_a_variable()
            => Assert.Equal("ANALYZE FORMAT=JSON select 1 into @v", Check("select 1 into @v", analyze: true, MariaDb).Text);

        [Theory]
        [InlineData("select 1")]
        [InlineData("with x as (select 1) select * from x")]
        [InlineData("table t")]
        [InlineData("values row(1, 2)")]
        [InlineData("(select 1) union (select 2)")]
        public void A_query_is_read_in_a_read_only_transaction(string script)
        {
            foreach (var analyze in new[] { false, true })
            {
                var request = Check(script, analyze);

                Assert.True(request.ReadOnly);
                Assert.EndsWith("START TRANSACTION READ ONLY", request.Setup, StringComparison.Ordinal);
            }
        }

        [Theory]
        [InlineData("insert into t values (1)")]
        [InlineData("update t set a = 1")]
        [InlineData("delete from t")]
        [InlineData("replace into t values (1)")]
        // Both servers refuse to explain a change in a read-only transaction, MariaDB also FOR UPDATE, and MySQL a WITH … DELETE.
        [InlineData("select * from t for update")]
        [InlineData("with x as (select 1) delete from t where a in (select * from x)")]
        public void Explain_of_a_change_is_read_in_an_ordinary_transaction(string script)
        {
            var request = Check(script);

            Assert.False(request.ReadOnly);
            Assert.EndsWith("START TRANSACTION", request.Setup, StringComparison.Ordinal);
            Assert.DoesNotContain("READ ONLY", request.Setup, StringComparison.Ordinal);
        }

        [Fact]
        public void Explain_Analyze_is_always_read_only()
        {
            Assert.True(Check("select * from t for update", analyze: true).ReadOnly);
            Assert.True(Check("with x as (select 1) delete from t where a in (select * from x)", analyze: true).ReadOnly);
        }

        [Fact]
        public void What_is_sent_on_MySQL()
        {
            var explain = Check("select * from film");
            var analyze = Check("select * from film", analyze: true);

            Assert.Equal("EXPLAIN FORMAT=JSON select * from film", explain.Text);
            Assert.Equal("EXPLAIN ANALYZE FORMAT=JSON select * from film", analyze.Text);
            // 8.4 writes version 1 unless told, and its ANALYZE refuses that (1235).
            Assert.Equal("SET SESSION explain_json_format_version = 2; START TRANSACTION READ ONLY", explain.Setup);
            Assert.Equal(explain.Setup, analyze.Setup);
        }

        [Fact]
        public void What_is_sent_on_MariaDB()
        {
            Assert.Equal("EXPLAIN FORMAT=JSON select * from film", Check("select * from film", server: MariaDb).Text);
            Assert.Equal("ANALYZE FORMAT=JSON select * from film", Check("select * from film", analyze: true, MariaDb).Text);
            Assert.Equal("START TRANSACTION READ ONLY", Check("select 1", server: MariaDb).Setup);
            Assert.Equal("START TRANSACTION", Check("delete from t", server: MariaDb).Setup);
        }

        [Fact]
        public void The_statement_is_sent_as_typed_with_its_leading_comment_after_a_blank()
        {
            // A blank, not a line break: the server's "at line 2" then counts as in the editor. The comment ends at its own line break.
            var request = Check("-- note\n  select *\nfrom film");

            Assert.Equal("EXPLAIN FORMAT=JSON -- note\n  select *\nfrom film", request.Text);
            Assert.Equal(2, request.Statement.Line);
            Assert.Equal(0, request.Statement.Offset);
        }

        [Theory]
        [InlineData(8, 0, 39)]
        [InlineData(8, 2, 0)]
        [InlineData(5, 7, 44)]
        public void MySQL_before_8_3_is_refused_with_its_name(int major, int minor, int patch)
        {
            var server = new MySqlServerInfo(false, new Version(major, minor, patch));

            Assert.Equal(MySqlExplain.NeedsNewerMySqlMessage(server), Refusal("select 1", server: server));
            Assert.Equal(MySqlExplain.NeedsNewerMySqlMessage(server), Refusal("select 1", analyze: true, server));
            Assert.Contains($"This server is MySQL {major}.{minor}.", MySqlExplain.NeedsNewerMySqlMessage(server), StringComparison.Ordinal);
            // Plain EXPLAIN, which every version has (FORMAT=TREE came with 8.0.16).
            Assert.EndsWith("Run EXPLAIN followed by the statement instead.", MySqlExplain.NeedsNewerMySqlMessage(server), StringComparison.Ordinal);
        }

        [Fact]
        public void The_statement_is_checked_before_the_version()
            => Assert.Equal(MySqlExplain.NotExplainableMessage, Refusal("call p()", server: new MySqlServerInfo(false, new Version(8, 0, 39))));

        [Fact]
        public void A_plan_of_one_step_that_says_nothing_is_recognised_in_both_shapes()
        {
            Assert.True(MySqlExplain.HasNoPlan("""{"query": "update ...", "operation": "<not executable by iterator executor>", "query_type": "update"}"""));
            Assert.True(MySqlExplain.HasNoPlan("""{"query": "delete ...", "query_plan": {"operation": "<not executable by iterator executor>"}, "json_schema_version": "2.0"}"""));
        }

        [Theory]
        [InlineData("""{"operation": "Table scan on t", "estimated_rows": 1}""")]
        [InlineData("""{"query_plan": {"operation": "Update t (immediate)", "inputs": [{"operation": "Rows fetched before execution"}]}}""")]
        [InlineData("""{"query_block": {"select_id": 1}}""")]
        [InlineData("""[1, 2]""")]
        [InlineData("not json")]
        public void Any_other_answer_is_left_to_the_viewer(string json)
            => Assert.False(MySqlExplain.HasNoPlan(json));
    }
}
