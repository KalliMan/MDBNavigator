using MDBNavigator.Workbench.Application.Assistant;

namespace MDBNavigator.API.Tests
{
    // How a model's answer is split into prose and SQL: pure.
    public class AssistantAnswerParserTests
    {
        [Fact]
        public void A_sql_block_becomes_the_sql_and_the_rest_the_text()
        {
            var (text, sql) = AssistantAnswerParser.Parse(AssistantTask.Write,
                "```sql\nselect title from film order by length desc limit 10;\n```\nLongest first.");

            Assert.Equal("select title from film order by length desc limit 10;", sql);
            Assert.Equal("Longest first.", text);
        }

        [Fact]
        public void A_plans_explanation_can_have_a_sql_block()
        {
            var (text, sql) = AssistantAnswerParser.Parse(AssistantTask.ExplainPlan,
                "Most of the work is the Seq Scan on rental.\n```sql\ncreate index on rental (status);\n```");

            Assert.Equal("create index on rental (status);", sql);
            Assert.Equal("Most of the work is the Seq Scan on rental.", text);
        }

        [Fact]
        public void A_bare_fence_works()
        {
            var (text, sql) = AssistantAnswerParser.Parse(AssistantTask.Write, "Here:\n```\nselect 1\n```");

            Assert.Equal("select 1", sql);
            Assert.Equal("Here:", text);
        }

        [Fact]
        public void A_postgresql_fence_works_in_any_case()
        {
            var (_, sql) = AssistantAnswerParser.Parse(AssistantTask.Fix, "```PostgreSQL\nselect 2\n```");

            Assert.Equal("select 2", sql);
        }

        [Fact]
        public void No_block_gives_no_sql_and_the_whole_answer_as_text()
        {
            var (text, sql) = AssistantAnswerParser.Parse(AssistantTask.Write, "The schema has no table for that.");

            Assert.Null(sql);
            Assert.Equal("The schema has no table for that.", text);
        }

        [Fact]
        public void An_empty_block_gives_no_sql()
        {
            var (text, sql) = AssistantAnswerParser.Parse(AssistantTask.Write, "Nothing fits.\n```sql\n  \n```");

            Assert.Null(sql);
            Assert.Equal("Nothing fits.", text);
        }

        [Fact]
        public void Only_the_first_block_is_the_sql()
        {
            var (text, sql) = AssistantAnswerParser.Parse(AssistantTask.Write, "```sql\nselect 1\n```\nor\n```sql\nselect 2\n```");

            Assert.Equal("select 1", sql);
            Assert.Contains("select 2", text);
        }

        [Fact]
        public void Think_spans_are_removed()
        {
            var (text, sql) = AssistantAnswerParser.Parse(AssistantTask.Write,
                "<think>The user wants films.\n```sql\nselect wrong\n```</think>\n```sql\nselect right\n```");

            Assert.Equal("select right", sql);
            Assert.Equal("", text);
        }

        [Fact]
        public void Blank_lines_left_by_the_block_are_collapsed()
        {
            var (text, _) = AssistantAnswerParser.Parse(AssistantTask.Write, "First.\n\n```sql\nselect 1\n```\n\n\nSecond.");

            Assert.Equal("First.\n\nSecond.", text);
        }

        [Fact]
        public void Explain_keeps_the_text_untouched_apart_from_think_spans()
        {
            var answer = "Returns ten rows.\n- Sorts by length\n```sql\nselect 1\n```";

            var (text, sql) = AssistantAnswerParser.Parse(AssistantTask.Explain, "<think>hmm</think>\n" + answer + "\n");

            Assert.Equal(answer, text);
            Assert.Null(sql);
        }
    }
}
