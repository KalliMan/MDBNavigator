using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The GO rules of spec decision 3 and "Running scripts", mirroring PostgresScriptSplitterTests.
    public class SqlServerScriptSplitterTests
    {
        private static string[] Texts(string script) =>
            SqlServerScriptSplitter.Split(script).Select(b => b.Text).ToArray();

        private static int[] Lines(string script) =>
            SqlServerScriptSplitter.Split(script).Select(b => b.Line).ToArray();

        [Fact]
        public void A_script_without_GO_is_one_batch()
        {
            var batch = Assert.Single(SqlServerScriptSplitter.Split("select 1; select 2"));

            Assert.Equal("select 1; select 2", batch.Text);
            Assert.Equal(1, batch.Line);
            Assert.Equal(0, batch.Offset);
        }

        [Fact]
        public void A_GO_line_splits_the_script()
        {
            Assert.Equal(["select 1", "select 2"], Texts("select 1\nGO\nselect 2"));
        }

        [Theory]
        [InlineData("go")]
        [InlineData("Go")]
        [InlineData("  GO  ")]
        [InlineData("\tGO\t")]
        [InlineData("GO -- next part")]
        [InlineData("GO--next part")]
        [InlineData("GO\r")]
        public void A_GO_line_may_have_any_case_blanks_and_a_line_comment(string goLine)
        {
            Assert.Equal(["select 1", "select 2"], Texts($"select 1\n{goLine}\nselect 2"));
        }

        [Fact]
        public void Windows_line_ends_split_too()
        {
            var script = "select 1\r\nGO\r\nselect 2\r\n";

            Assert.Equal(["select 1", "select 2"], Texts(script));
            Assert.Equal([1, 3], Lines(script));
        }

        // SQL Server ends a -- comment at a lone \r, but counts lines by \n only.
        [Fact]
        public void A_lone_carriage_return_ends_a_line_comment()
        {
            Assert.Equal(["select 1 -- c\r/* x\nGO\n*/", "select 2"], Texts("select 1 -- c\r/* x\nGO\n*/\nGO\nselect 2"));
            Assert.Equal([1], Lines("-- c\rselect 1"));
            Assert.Equal([2], Lines("-- c\r\nselect 1"));
            Assert.True(SqlServerScriptSplitter.Split("select 1 -- c\rdelete from t")[0].HasNonReadingWord);
        }

        // "GO -- c\rselect 2" isn't a line with only GO: the server would run the select.
        [Fact]
        public void Code_after_a_GO_lines_comment_makes_it_no_GO_line()
        {
            Assert.Single(SqlServerScriptSplitter.Split("select 1 as\nGO -- c\r, 2 as b\nselect 3"));
            Assert.Equal(["select 1", "select 2"], Texts("select 1\r\nGO -- c\r\nselect 2"));
        }

        // SQL Server reads a zero-width space as a blank, so this inserts.
        [Fact]
        public void A_zero_width_space_ends_a_word()
        {
            var batch = Assert.Single(SqlServerScriptSplitter.Split("select\u200B1 insert\u200Binto t values (1)"));

            Assert.Equal("SELECT", batch.LeadingWord);
            Assert.True(batch.HasNonReadingWord);
        }

        [Theory]
        [InlineData("GOTO done")]
        [InlineData("GO1")]
        [InlineData("GO;")]
        [InlineData("GO /* c */")]
        [InlineData("select 1 GO")]
        [InlineData("GO select 2")]
        public void A_line_with_more_than_GO_does_not_split(string line)
        {
            Assert.Single(SqlServerScriptSplitter.Split($"select 1\n{line}\nselect 3"));
        }

        [Theory]
        [InlineData("/*\nGO\n*/")]
        [InlineData("/* outer /* inner */\nGO\n*/")]
        [InlineData("'\nGO\n'")]
        [InlineData("N'\nGO\n'")]
        [InlineData("'it''s\nGO\n'")]
        [InlineData("[\nGO\n]")]
        [InlineData("[a]]\nGO\n]")]
        [InlineData("\"\nGO\n\"")]
        public void A_GO_inside_a_comment_a_string_or_a_name_does_not_split(string middle)
        {
            Assert.Single(SqlServerScriptSplitter.Split($"select {middle} as x"));
        }

        [Fact]
        public void A_GO_after_a_nested_comment_still_splits()
        {
            Assert.Equal(2, SqlServerScriptSplitter.Split("select 1 /* a /* b */ c */\nGO\nselect 2").Count);
        }

        [Fact]
        public void A_line_comment_hides_a_GO_on_its_own_line_only()
        {
            Assert.Equal(["select 1 -- GO", "select 2"], Texts("select 1 -- GO\nGO\nselect 2"));
        }

        [Theory]
        [InlineData("GO 5")]
        [InlineData("go 1")]
        [InlineData("  GO 10 -- ten times")]
        public void GO_with_a_count_is_refused_with_its_line(string goLine)
        {
            var error = Assert.Throws<InvalidScriptException>(() => SqlServerScriptSplitter.Split($"select 1\nGO\nselect 2\n{goLine}\nselect 3"));

            Assert.Equal("GO with a count isn't supported (line 4): each batch runs once. Repeat the batch, or loop with WHILE.", error.Message);
        }

        [Fact]
        public void GO_with_a_count_is_refused_even_after_batches_that_could_run()
        {
            Assert.Throws<InvalidScriptException>(() => SqlServerScriptSplitter.Split("select 1\nGO\nselect 2\nGO 2"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   \n\n")]
        [InlineData("GO")]
        [InlineData("GO\nGO\n")]
        [InlineData("-- only a comment")]
        [InlineData("/* only a comment */\nGO")]
        public void Empty_batches_are_dropped(string script)
        {
            Assert.Empty(SqlServerScriptSplitter.Split(script));
        }

        [Fact]
        public void Empty_batches_between_GO_lines_are_dropped()
        {
            Assert.Equal(["select 1", "select 2"], Texts("GO\nselect 1\nGO\n\nGO\n-- nothing\nGO\nselect 2\nGO\n"));
        }

        [Fact]
        public void Lines_point_at_the_first_character_that_is_not_blank_or_a_comment()
        {
            var script = "\n\n  select 1\nGO\n-- second\n/* still\n   second */\nselect 2";

            Assert.Equal([3, 8], Lines(script));
        }

        [Fact]
        public void Texts_are_trimmed_and_offsets_point_at_their_first_character()
        {
            var script = "  \n\nselect 1  \nGO\n\n  select 2  \n";
            var batches = SqlServerScriptSplitter.Split(script);

            Assert.Equal(["select 1", "select 2"], batches.Select(b => b.Text));
            Assert.All(batches, b => Assert.Equal(b.Text, script.Substring(b.Offset, b.Text.Length)));
            Assert.Equal([4, 21], batches.Select(b => b.Offset));
        }

        [Fact]
        public void A_leading_comment_is_inside_the_offset()
        {
            var batch = Assert.Single(SqlServerScriptSplitter.Split("-- c\nselect 1"));

            Assert.Equal(0, batch.Offset);
            Assert.Equal(2, batch.Line);
            Assert.Equal("-- c\nselect 1", batch.Text);
        }

        [Fact]
        public void Lines_count_inside_strings_names_and_comments()
        {
            Assert.Equal([1, 7], Lines("select 'a\nb', [c\nd] /* e\nf */\n-- g\nGO\nselect 2"));
        }

        [Fact]
        public void An_unclosed_string_runs_to_the_end_and_hides_GO()
        {
            Assert.Single(SqlServerScriptSplitter.Split("select 'abc\nGO\nselect 2"));
        }

        [Fact]
        public void An_unclosed_comment_runs_to_the_end()
        {
            Assert.Single(SqlServerScriptSplitter.Split("select 1 /* open\nGO\nselect 2"));
        }

        [Theory]
        [InlineData("select 1", "SELECT")]
        [InlineData("  With c as (select 1 v) select v from c", "WITH")]
        [InlineData(";WITH c as (select 1 v) select v from c", "WITH")]
        [InlineData("-- c\n/* d */ SELECT 1", "SELECT")]
        [InlineData("insert into t values (1)", "INSERT")]
        [InlineData("(select 1)", null)]
        [InlineData("[select]", null)]
        [InlineData("'select'", null)]
        public void The_leading_word_is_the_first_keyword(string sql, string? word)
        {
            Assert.Equal(word, Assert.Single(SqlServerScriptSplitter.Split(sql)).LeadingWord);
        }

        [Theory]
        [InlineData("select 1", 1)]
        [InlineData("select 1; select 2", 2)]
        [InlineData("select 1 select 2", 2)]
        [InlineData("select 1 union select 2", 1)]
        [InlineData("select 1 union all select 2 except select 3 intersect select 4", 1)]
        [InlineData("select * from (select 1 a) x where exists (select 1)", 1)]
        [InlineData("with c as (select 1 v) select v from c", 1)]
        [InlineData("select 'select', [select] from t -- select\n/* select */", 1)]
        [InlineData("update t set a = 1", 0)]
        public void Top_level_selects_are_counted(string sql, int count)
        {
            Assert.Equal(count, Assert.Single(SqlServerScriptSplitter.Split(sql)).TopLevelSelects);
        }

        [Theory]
        [InlineData("select 1; insert into t values (1)", true)]
        [InlineData("select a into #t from b", true)]
        [InlineData("select 1 exec p", true)]
        [InlineData("select * from t; set nocount on", true)]
        [InlineData("select * from t where c = 'insert' and [update] = 1 -- delete\n/* drop */", false)]
        [InlineData("select dbo.update from t", false)]
        [InlineData("select @insert, #delete from t", false)]
        [InlineData("select case when a = 1 then 'x' end from t order by a offset 0 rows fetch next 5 rows only", false)]
        [InlineData("select * from (select a from t order by a offset 0 rows fetch first 1 row only) x", false)]
        [InlineData("select 1; fetch next from c", true)]
        [InlineData("select 1; readtext t.c @p 0 10", true)]
        public void Words_that_change_something_are_noticed_outside_strings_names_and_comments(string sql, bool expected)
        {
            Assert.Equal(expected, Assert.Single(SqlServerScriptSplitter.Split(sql)).HasNonReadingWord);
        }

        // SQL Server ends a number before the keyword (each was run on 2022, in a transaction: these commit, the others don't).
        [Theory]
        [InlineData("select 1commit", true)]
        [InlineData("select 1.commit", true)]
        [InlineData("select .5commit", true)]
        [InlineData("select 1e5commit", true)]
        [InlineData("select 1ecommit", true)]
        [InlineData("select 1.5E+commit", true)]
        [InlineData("select $1commit", true)]
        [InlineData("select $.commit", true)]
        [InlineData("select $1,0commit", true)]
        [InlineData("select $-.commit tran", true)]
        [InlineData("select $+.commit tran", true)]
        [InlineData("select $-1commit tran", true)]
        [InlineData("select $-commit tran", true)]
        [InlineData("select $+-1commit tran", true)]
        [InlineData("select $--.commit tran", false)]
        [InlineData("select \u20AC1commit", true)]
        [InlineData("select \u00A3commit", true)]
        [InlineData("select a from t where 1=1rollback", true)]
        [InlineData("select 0x1g drop table t", true)]
        [InlineData("select 0x1commit", false)]
        [InlineData("select 0xdrop", false)]
        [InlineData("select 1xcommit", false)]
        [InlineData("select a\u20ACcommit from t", false)]
        [InlineData("select t1.commit from t1", false)]
        public void A_keyword_right_after_a_number_is_noticed(string sql, bool expected)
        {
            Assert.Equal(expected, Assert.Single(SqlServerScriptSplitter.Split(sql)).HasNonReadingWord);
        }

        // SQL Server reads a no-break space or an ideographic space as a blank, so keywords on either side stay keywords.
        [Theory]
        [InlineData("\u00A0")]
        [InlineData("\u3000")]
        public void White_space_beyond_ASCII_separates_words(string space)
        {
            var create = Assert.Single(SqlServerScriptSplitter.Split($"select 1; create{space}table t (id int)"));
            var leading = Assert.Single(SqlServerScriptSplitter.Split($"create{space}table t (id int)"));
            var union = Assert.Single(SqlServerScriptSplitter.Split($"select{space}1{space}union{space}select 2"));

            Assert.True(create.HasNonReadingWord);
            Assert.Equal("CREATE", leading.LeadingWord);
            Assert.Equal("SELECT", union.LeadingWord);
            Assert.Equal(1, union.TopLevelSelects);
        }

        [Fact]
        public void Each_batch_has_its_own_words()
        {
            var batches = SqlServerScriptSplitter.Split("insert into t values (1)\nGO\nselect 1");

            Assert.Equal(["INSERT", "SELECT"], batches.Select(b => b.LeadingWord));
            Assert.Equal([true, false], batches.Select(b => b.HasNonReadingWord));
        }
    }
}
