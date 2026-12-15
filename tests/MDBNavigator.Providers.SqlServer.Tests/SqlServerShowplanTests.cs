using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // What Explain and Explain Analyze accept, and how SQL Server's plans become one document; mirrors PostgresExplainTests.
    public class SqlServerShowplanTests
    {
        [Theory]
        [InlineData("select 1")]
        [InlineData(";with c as (select 1 v) select v from c")]
        [InlineData("insert t values (1)")]
        [InlineData("update t set a = 1")]
        [InlineData("delete t")]
        [InlineData("merge t using s on t.id = s.id when matched then delete;")]
        [InlineData("-- note\ndeclare @id int = 5; select * from t where id = @id")]
        [InlineData("select 1; if @@rowcount > 0 begin update t set a = 1 end")]
        [InlineData("select [commit], t.[exec], 'drop' from t -- rollback")]
        public void Both_take_queries_and_changes(string script)
        {
            Assert.Equal(script, SqlServerShowplan.Check(script, analyze: false).Text);
            Assert.Equal(script, SqlServerShowplan.Check(script, analyze: true).Text);
        }

        [Theory]
        [InlineData("", SqlServerShowplan.NoStatementMessage)]
        [InlineData("-- nothing\nGO", SqlServerShowplan.NoStatementMessage)]
        [InlineData("select 1\nGO\nselect 2", SqlServerShowplan.SeveralBatchesMessage)]
        [InlineData("create table t (a int)", SqlServerShowplan.NotExplainableMessage)]
        [InlineData("exec p", SqlServerShowplan.NotExplainableMessage)]
        [InlineData("p", SqlServerShowplan.NotExplainableMessage)]
        [InlineData("set showplan_xml off", SqlServerShowplan.NotExplainableMessage)]
        [InlineData("(select 1)", SqlServerShowplan.NotExplainableMessage)]
        public void Both_refuse_anything_else(string script, string message)
        {
            Assert.Equal(message, Assert.Throws<InvalidScriptException>(() => SqlServerShowplan.Check(script, analyze: false)).Message);
            Assert.Equal(message, Assert.Throws<InvalidScriptException>(() => SqlServerShowplan.Check(script, analyze: true)).Message);
        }

        // Each of these could keep a change, or run something a rollback can't undo.
        [Theory]
        [InlineData("delete t; commit", "COMMIT")]
        [InlineData("select 1; rollback; delete t", "ROLLBACK")]
        [InlineData("insert t exec p", "EXEC")]
        [InlineData("select 1; execute ('commit')", "EXECUTE")]
        [InlineData("select 1; set implicit_transactions off", "IMPLICIT_TRANSACTIONS")]
        [InlineData("select 1; set ansi_defaults off", "ANSI_DEFAULTS")]
        [InlineData("select 1; truncate table t", "TRUNCATE")]
        [InlineData("select 1; drop table t", "DROP")]
        [InlineData("select 1 shutdown", "SHUTDOWN")]
        [InlineData("delete t where 1=1commit", "COMMIT")]
        [InlineData("select * from openquery(s, 'delete t')", "OPENQUERY")]
        [InlineData("insert openrowset('p', 's', t) values (1)", "OPENROWSET")]
        [InlineData("delete opendatasource('p', 's').d.s.t", "OPENDATASOURCE")]
        public void Only_analyze_refuses_what_a_rollback_may_not_undo(string script, string word)
        {
            SqlServerShowplan.Check(script, analyze: false);

            var error = Assert.Throws<InvalidScriptException>(() => SqlServerShowplan.Check(script, analyze: true));

            Assert.Equal(SqlServerShowplan.NotForAnalyzeMessage(word), error.Message);
        }

        // A trigger fires only for a statement that changes rows; a name that holds the word doesn't count.
        [Theory]
        [InlineData("select 1", false)]
        [InlineData("select updated_at, last_update, insert_count, merged, deleted from t", false)]
        [InlineData("select 1; insert t values (1)", true)]
        [InlineData("update t set a = 1", true)]
        [InlineData("delete t", true)]
        [InlineData("merge t using s on t.id = s.id when matched then delete;", true)]
        [InlineData("select 1 /* update */", true)]
        public void Only_a_whole_word_that_changes_rows_may_fire_a_trigger(string script, bool expected)
        {
            Assert.Equal(expected, SqlServerShowplan.MayFireTrigger(SqlServerShowplan.Check(script, analyze: false)));
        }

        private static string Plan(string inner) => $"<ShowPlanXML Version=\"1\"><BatchSequence>{inner}</BatchSequence></ShowPlanXML>";

        [Fact]
        public void Several_plans_become_one_document()
        {
            var plans = new SqlServerShowplan.Plans();
            plans.Add(Plan("<Batch><QueryPlan/></Batch>"));
            plans.Add("a user's own result set, named like a plan");
            plans.Add(Plan("<Batch n=\"2\"/>"));

            Assert.Equal(Plan("<Batch><QueryPlan/></Batch><Batch n=\"2\"/>"), plans.ToString());
        }

        [Fact]
        public void The_value_another_query_was_compiled_with_is_left_out()
        {
            var plans = new SqlServerShowplan.Plans();
            plans.Add(Plan("<QueryPlan><ColumnReference Column=\"@id\" ParameterCompiledValue=\"N'secret &quot;x&quot;'\" ParameterRuntimeValue=\"(5)\"/></QueryPlan>"));

            Assert.Equal(Plan("<QueryPlan><ColumnReference Column=\"@id\" ParameterRuntimeValue=\"(5)\"/></QueryPlan>"), plans.ToString());
        }

        [Fact]
        public void No_plan_at_all_is_said_so()
        {
            Assert.Equal(SqlServerShowplan.NoPlanMessage, Assert.Throws<InvalidScriptException>(() => new SqlServerShowplan.Plans().ToString()).Message);

            // What Explain answers for "select 1".
            var plans = new SqlServerShowplan.Plans();
            plans.Add(Plan("<Batch><Statements><StmtSimple StatementText=\"select 1\"/></Statements></Batch>"));
            Assert.Equal(SqlServerShowplan.NoPlanMessage, Assert.Throws<InvalidScriptException>(() => plans.ToString()).Message);
        }

        [Fact]
        public void A_loop_stops_at_the_limit()
        {
            var plans = new SqlServerShowplan.Plans();
            for (var i = 0; i < SqlServerShowplan.MaxPlans; i++)
            {
                plans.Add(Plan("<QueryPlan/>"));
            }

            Assert.Equal(SqlServerShowplan.TooManyPlansMessage, Assert.Throws<InvalidScriptException>(() => plans.Add(Plan("<QueryPlan/>"))).Message);
        }
    }
}
