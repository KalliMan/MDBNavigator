using MDBNavigator.Providers.Abstractions;
using System.Text.Json;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // What a plan request may hold, and the JSON that goes to the UI (plan 2.21h). The display map is one that a real server gave.
    public class OracleExplainTests
    {
        private static OracleStatement Check(string script, bool analyze = false) => OracleExplain.Check(OracleScriptSplitter.Split(script).Statements, analyze);

        [Theory]
        [InlineData("select 1 from dual;")]
        [InlineData("  (select 1 from dual) union all (select 2 from dual)")]
        [InlineData("with a as (select 1 x from dual) select * from a")]
        [InlineData("/* insert */ -- delete\nselect 1 from dual")]
        public void Both_take_a_query(string script)
        {
            var analyzed = Check(script, analyze: true);
            var explained = Check(script);

            Assert.Equal(OracleScriptSplitter.Split(script).Statements[0], analyzed);
            Assert.Equal(OracleExplain.Prefix + analyzed.Text, explained.Text);
            Assert.Equal((analyzed.Line, analyzed.Offset, OracleExplain.Prefix.Length), (explained.Line, explained.Offset, explained.PrefixLength));
        }

        [Theory]
        [InlineData("insert into t values (1)")]
        [InlineData("update t set a = 1")]
        [InlineData("delete t")]
        [InlineData("merge into t using u on (t.a = u.a) when matched then update set b = 1")]
        [InlineData("create table t as select 1 a from dual")]
        [InlineData("create index i on t (a)")]
        [InlineData("alter index i rebuild")]
        public void Only_Explain_takes_what_changes_something(string script)
        {
            Assert.StartsWith(OracleExplain.Prefix, Check(script).Text, StringComparison.Ordinal);
            Assert.Equal(OracleExplain.NotForAnalyzeMessage, Assert.Throws<InvalidScriptException>(() => Check(script, analyze: true)).Message);
        }

        [Theory]
        [InlineData("", OracleExplain.NoStatementMessage)]
        [InlineData("-- nothing", OracleExplain.NoStatementMessage)]
        [InlineData("select 1 from dual; select 2 from dual", OracleExplain.SeveralStatementsMessage)]
        [InlineData("explain plan for select 1 from dual", OracleExplain.AlreadyExplainMessage)]
        [InlineData("begin null; end;", OracleExplain.NotExplainableMessage)]
        [InlineData("exec p", OracleExplain.NotExplainableMessage)]
        [InlineData("lock table t in share mode", OracleExplain.NotExplainableMessage)]
        [InlineData("commit", OracleExplain.NotExplainableMessage)]
        [InlineData("\"SELECT\" 1", OracleExplain.NotExplainableMessage)]
        public void The_rest_is_refused_with_a_reason(string script, string message)
        {
            Assert.Equal(message, Assert.Throws<InvalidScriptException>(() => Check(script)).Message);
            Assert.Equal(message, Assert.Throws<InvalidScriptException>(() => Check(script, analyze: true)).Message);
        }

        // Counted from the beginning of what was sent, with the app's words in it. The last five characters once counted as EXEC's "END;".
        [Theory]
        [InlineData("select 'ö', nosuch from t", 13, 12)]
        [InlineData("select 1 from nosuch", 20, 20)]
        [InlineData("select 1 from t", -5, 0)]
        public void An_errors_place_is_one_of_the_users_statement(string script, int bytes, int expected)
        {
            var statement = Check(script);

            var index = OracleErrorPlace.InText(statement, 904, OracleExplain.Prefix.Length + bytes, "ORA-00904: x", "AL32UTF8");

            Assert.Equal(expected, OracleErrorPlace.FromOffset(statement, Assert.NotNull(index)));
        }

        [Fact]
        public void Every_name_of_the_server_is_read_from_sys()
        {
            Assert.Contains("into sys.plan_table$ for", OracleExplain.Prefix, StringComparison.Ordinal);
            foreach (var query in new[] { OracleExplain.EstimateQuery, OracleExplain.RightsQuery, OracleExplain.LastQuery, OracleExplain.MeasuredQuery })
            {
                Assert.Contains("from sys.", query, StringComparison.Ordinal);
                Assert.DoesNotContain("from v$", query, StringComparison.Ordinal);
            }
        }

        private static OraclePlanStep Step(int id, int? parent, string operation) => new(id, parent, operation, null, null, null, null, null, 1, 1, 1, null, null, null, null, null, null);

        private static JsonElement Json(IReadOnlyList<OraclePlanStep> steps, string? otherXml, double? elapsedMs = null)
            => JsonDocument.Parse(OracleExplain.ToJson(steps, otherXml, elapsedMs)).RootElement;

        private static string Shape(JsonElement plan) => string.Join(" ", plan.GetProperty("steps").EnumerateArray()
            .Select(step => $"{step.GetProperty("id")}<{(step.TryGetProperty("parent", out var parent) ? parent.ToString() : "-")}:{step.GetProperty("operation").GetString()}"));

        private static readonly OraclePlanStep[] Adaptive =
        [
            Step(0, null, "SELECT"), Step(1, 0, "HASH JOIN"), Step(2, 1, "NESTED LOOPS"), Step(3, 2, "COLLECTOR"), Step(4, 3, "A"), Step(5, 2, "B")
        ];

        private const string Map = """
            <other_xml><info type="db_version">23.0.0.0</info><info type="adaptive_plan" note="y">yes</info><info type="has_plsql">yes</info>
            <display_map><row op="1" dis="1" par="0" prt="0" dep="1" skp="0"/><row op="2" dis="1" par="1" prt="0" dep="1" skp="1"/>
            <row op="3" dis="1" par="1" prt="0" dep="1" skp="1"/><row op="4" dis="2" par="1" prt="0" dep="2" skp="0"/>
            <row op="5" dis="3" par="1" prt="0" dep="2" skp="0"/></display_map></other_xml>
            """;

        [Fact]
        public void An_adaptive_plan_is_shown_as_it_ran()
        {
            var plan = Json(Adaptive, Map);

            Assert.Equal("0<-:SELECT 1<0:HASH JOIN 2<1:A 3<1:B", Shape(plan));
            Assert.Equal("""{"adaptive_plan":"yes","has_plsql":"yes"}""", plan.GetProperty("notes").GetRawText());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("<other_xml></other_xml>")]
        [InlineData("<other_xml><display_map>")]
        // A step that the map doesn't know, and a parent that isn't there.
        [InlineData("""<other_xml><display_map><row op="1" dis="1" par="0" skp="0"/></display_map></other_xml>""")]
        [InlineData("""<other_xml><display_map><row op="1" dis="1" par="9" skp="0"/><row op="2" dis="2" par="1" skp="0"/><row op="3" dis="3" par="1" skp="0"/><row op="4" dis="4" par="1" skp="0"/><row op="5" dis="5" par="1" skp="0"/></display_map></other_xml>""")]
        public void Without_a_map_that_fits_all_steps_stay(string? otherXml)
        {
            var plan = Json(Adaptive, otherXml);

            Assert.Equal(6, plan.GetProperty("steps").GetArrayLength());
            Assert.False(plan.TryGetProperty("notes", out _));
        }

        [Fact]
        public void What_isnt_there_is_left_out_and_text_stays_readable()
        {
            var json = OracleExplain.ToJson([Step(0, null, "SELECT STATEMENT") with { Filter = "\"T\">'ö'", Cost = 1e20 }], null, null);

            Assert.Equal("""{"steps":[{"id":0,"operation":"SELECT STATEMENT","cost":1E+20,"rows":1,"bytes":1,"filter":"\"T\">'ö'"}]}""", json);
        }
    }
}
