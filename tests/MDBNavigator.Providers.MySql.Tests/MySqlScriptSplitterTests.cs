using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.MySql.Tests
{
    // The splitter's rules (spec, "Running scripts"; plan 2.10b, section 5), compared with the mysql client and the servers.
    public class MySqlScriptSplitterTests
    {
        private static readonly MySqlScriptRules MySql = new(BackslashEscapes: true, AnsiQuotes: false, IsMariaDb: false);
        private static readonly MySqlScriptRules MariaDb = new(BackslashEscapes: true, AnsiQuotes: false, IsMariaDb: true);

        // Every case also checks what 2.10c relies on: the text is where Offset says it is.
        private static IReadOnlyList<MySqlStatement> Split(string script, MySqlScriptRules? rules = null)
        {
            var statements = MySqlScriptSplitter.Split(script, rules ?? MySql);
            foreach (var statement in statements)
            {
                Assert.Equal(statement.Text, script.Substring(statement.Offset, statement.Text.Length));
            }
            return statements;
        }

        private static string[] Texts(string script, MySqlScriptRules? rules = null) => Split(script, rules).Select(statement => statement.Text).ToArray();

        [Fact]
        public void A_semicolon_ends_a_statement()
        {
            var statements = Split("select 1;select 2");

            Assert.Equal(["select 1", "select 2"], statements.Select(statement => statement.Text));
            Assert.Equal([0, 9], statements.Select(statement => statement.Offset));
        }

        [Fact]
        public void A_semicolon_inside_a_string_does_not_split_and_a_doubled_quote_stays_inside()
        {
            var statements = Split("select 'a;''b', \"c;\"\"d\", 'e\\';f';select 2;");

            Assert.Equal([0, 33], statements.Select(statement => statement.Offset));
            Assert.Equal("select 'a;''b', \"c;\"\"d\", 'e\\';f'", statements[0].Text);
            Assert.Equal("select 2", statements[1].Text);
        }

        [Theory]
        [InlineData("select 1 as `a;``b`;select 2")]
        [InlineData("select 1 as `a\\`;select 2")]
        public void A_semicolon_inside_a_name_in_backticks_does_not_split_and_a_backslash_means_nothing_there(string script)
            => Assert.Equal(2, Split(script).Count);

        [Fact]
        public void Two_dashes_are_a_comment_only_before_a_blank()
            => Assert.Equal(["select 5--1", "select 2"], Texts("select 5--1;select 2"));

        [Theory]
        [InlineData("select 1 -- a;b'\n;select 2")]
        [InlineData("select 1 --\ta;b'\n;select 2")]
        [InlineData("select 1 --\u0001a;b'\n;select 2")]
        [InlineData("select 1 --\n;select 2")]
        [InlineData("select 1 # a;b'\n;select 2")]
        public void A_line_comment_runs_to_the_end_of_the_line(string script)
        {
            var statements = Split(script);

            Assert.Equal(2, statements.Count);
            Assert.Equal("select 2", statements[1].Text);
            Assert.Equal(2, statements[1].Line);
        }

        [Fact]
        public void Two_dashes_at_the_end_of_the_script_are_a_comment()
            => Assert.Single(Split("select 1 --"));

        [Fact]
        public void A_semicolon_inside_a_block_comment_does_not_split()
            => Assert.Equal(2, Split("select 1 /* a;b' */;select 2").Count);

        [Fact]
        public void Block_comments_do_not_nest()
            => Assert.Equal(2, Split("select 1 /* a /* b */ +1 */;select 2").Count);

        [Theory]
        [InlineData("select 1 /* a ; select 2")]
        [InlineData("select 'a ; select 2")]
        public void An_unclosed_comment_or_string_takes_the_rest_of_the_script(string script)
            => Assert.Single(Split(script));

        [Theory]
        [InlineData("select 1 /*! +1; */;select 2")]
        [InlineData("select 1 /*!50003 , 'a*/;b' */;select 2")]
        [InlineData("select 1 /*! , 2 /* in */ , 3 */;select 2")]
        public void An_executable_comment_is_part_of_its_statement_and_never_splits(string script)
        {
            var statements = Split(script);

            Assert.Equal(2, statements.Count);
            Assert.True(statements[0].HasExecutableComment);
            Assert.False(statements[1].HasExecutableComment);
        }

        [Fact]
        public void A_MariaDB_comment_is_executable_only_on_MariaDB()
        {
            const string script = "/*M!100100 set @a=1; */;select 2";

            var onMariaDb = Split(script, MariaDb);
            var onMySql = Split(script, MySql);

            Assert.Equal(["/*M!100100 set @a=1; */", "select 2"], onMariaDb.Select(statement => statement.Text));
            Assert.True(onMariaDb[0].HasExecutableComment);
            Assert.Equal("select 2", Assert.Single(onMySql).Text);
        }

        [Fact]
        public void Without_backslash_escapes_a_backslash_ends_nothing()
        {
            var rules = MySql with { BackslashEscapes = false };

            Assert.Equal(["select 'a\\'", "select 2"], Texts("select 'a\\';select 2", rules));
        }

        [Fact]
        public void With_ANSI_quotes_a_double_quoted_name_has_no_backslash_escape_but_a_string_has()
        {
            var rules = MySql with { AnsiQuotes = true };

            Assert.Equal(["select 1 as \"a\\\"", "select 'b\\';c'"], Texts("select 1 as \"a\\\";select 'b\\';c'", rules));
        }

        [Fact]
        public void DELIMITER_changes_the_separator_in_any_letter_case_and_the_line_is_never_sent()
        {
            var statements = Split("DeLiMiTeR $$\nselect 1; select 2$$\ndelimiter ;\nselect 3;");

            Assert.Equal(["select 1; select 2", "select 3"], statements.Select(statement => statement.Text));
            Assert.Equal([2, 4], statements.Select(statement => statement.Line));
            Assert.True(statements[0].HasSemicolon);
        }

        [Fact]
        public void DELIMITER_may_follow_blanks_and_have_a_tab_before_its_argument_and_a_rest_of_the_line()
        {
            var statement = Assert.Single(Split("  delimiter\t//  x\r\nselect 1 //"));

            Assert.Equal("select 1", statement.Text);
            Assert.Equal(2, statement.Line);
            Assert.Equal(19, statement.Offset);
        }

        [Theory]
        [InlineData("-- c\ndelimiter $$\nselect 1 $$")]
        [InlineData("/* c */ -- c\ndelimiter $$\nselect 1 $$")]
        public void DELIMITER_may_follow_comments_which_are_dropped(string script)
            => Assert.Equal("select 1", Assert.Single(Split(script)).Text);

        [Fact]
        public void DELIMITER_on_the_line_of_a_statement_that_ended_is_a_command()
            => Assert.Equal(["select 1", "select 2"], Texts("select 1; delimiter $$\nselect 2 $$"));

        [Fact]
        public void DELIMITER_in_the_middle_of_a_statement_is_text()
            => Assert.Equal(["select 1 as\ndelimiter $$", "select 2"], Texts("select 1 as\ndelimiter $$\n;select 2"));

        [Fact]
        public void The_delimiter_does_not_split_inside_strings_and_comments()
            => Assert.Equal(["select 'a$$b' /* $$ */", "select 2 -- $$"], Texts("delimiter $$\nselect 'a$$b' /* $$ */ $$ select 2 -- $$\n$$"));

        [Fact]
        public void The_delimiter_splits_in_the_middle_of_a_word()
            => Assert.Equal(["begin end", "select 2"], Texts("delimiter $$\nbegin end$$ select 2"));

        [Fact]
        public void A_delimiter_of_letters_is_compared_exactly()
            => Assert.Equal(["select 1 as x", "select 2 GO"], Texts("delimiter go\nselect 1 as x go\nselect 2 GO"));

        [Fact]
        public void A_quoted_delimiter_loses_its_quotes()
            => Assert.Equal("select 1", Assert.Single(Split("delimiter '$$'\nselect 1 $$")).Text);

        [Fact]
        public void A_hash_can_be_the_delimiter()
            => Assert.Equal(["select 1", "select 2"], Texts("delimiter #\nselect 1 #\nselect 2"));

        [Fact]
        public void A_delimiter_with_a_semicolon_in_it_is_taken_as_written()
            => Assert.Equal(["select 1", "select 2//"], Texts("delimiter //;\nselect 1 //;\nselect 2//"));

        [Theory]
        [InlineData("delimiter", "DELIMITER without a separator (line 1): write it like DELIMITER $$.")]
        [InlineData("select 1;\ndelimiter  \nselect 2", "DELIMITER without a separator (line 2): write it like DELIMITER $$.")]
        [InlineData("delimiter \\", "DELIMITER can't contain a backslash (line 1).")]
        [InlineData("delimiter '$$\nselect 1", "DELIMITER with a quote that isn't closed (line 1).")]
        public void A_bad_DELIMITER_line_is_refused_before_anything_runs(string script, string message)
            => Assert.Equal(message, Assert.Throws<InvalidScriptException>(() => MySqlScriptSplitter.Split(script, MySql)).Message);

        [Fact]
        public void A_no_break_space_is_not_white_space()
        {
            var statements = Split("select 1;\u00a0select 2");

            Assert.Equal(["select 1", "\u00a0select 2"], statements.Select(statement => statement.Text));
            Assert.Equal(9, statements[1].Offset);
        }

        [Fact]
        public void Under_another_delimiter_a_statement_can_hold_a_semicolon()
        {
            var statement = Assert.Single(Split("delimiter $$\nselect 1; insert into t values (1) $$"));

            Assert.True(statement.HasSemicolon);
        }

        [Fact]
        public void A_semicolon_in_a_string_under_another_delimiter_is_not_one()
        {
            var statements = Split("delimiter $$\nselect ';' $$ select 1; $$");

            Assert.Equal(["select ';'", "select 1;"], statements.Select(statement => statement.Text));
            Assert.False(statements[0].HasSemicolon);
            Assert.True(statements[1].HasSemicolon);
        }

        [Fact]
        public void A_word_that_starts_like_DELIMITER_is_not_the_command()
            => Assert.Equal(["delimiters $$", "select 1"], Texts("delimiters $$;select 1"));

        [Theory]
        [InlineData("")]
        [InlineData("-- x\n/* y */;;\n;")]
        public void A_script_of_nothing_has_no_statements(string script)
            => Assert.Empty(Split(script));

        [Fact]
        public void Lines_and_offsets_count_CRLF_once()
        {
            var statements = Split("\r\n-- a\r\n\r\nselect 1;\r\nselect\r\n2;");

            Assert.Equal([4, 5], statements.Select(statement => statement.Line));
            Assert.Equal([2, 21], statements.Select(statement => statement.Offset));
        }

        [Fact]
        public void A_dump_with_a_procedure_in_an_executable_comment_runs_as_two_statements()
        {
            var statements = Split("DELIMITER ;;\n/*!50003 CREATE PROCEDURE p() BEGIN SELECT 1; END */;;\nDELIMITER ;\ncall p();");

            Assert.Equal(["/*!50003 CREATE PROCEDURE p() BEGIN SELECT 1; END */", "call p()"], statements.Select(statement => statement.Text));
        }

        [Fact]
        public void Start_is_where_the_statement_begins_after_its_comments()
        {
            var statement = Assert.Single(Split("/* a, b */ -- c\nset @a = 1"));

            Assert.Equal("set @a = 1", statement.Text[statement.Start..]);
            Assert.Equal(2, statement.Line);
        }

        [Fact]
        public void An_executable_comment_is_not_a_comment_for_Start_and_Line()
        {
            var statement = Assert.Single(Split("-- c\n/*!40101 set names utf8 */"));

            Assert.StartsWith("/*!40101", statement.Text[statement.Start..]);
            Assert.Equal(2, statement.Line);
        }

        [Fact]
        public void LeadingWords_are_the_first_four_bare_words_in_upper_case()
        {
            Assert.Equal(["SELECT", "UNION", "SELECT"], Split("(select 1) union (select 2)")[0].LeadingWords);
            Assert.Equal(["CREATE", "OR", "REPLACE", "VIEW"], Split("create or replace view v as select 1")[0].LeadingWords);
        }

        [Fact]
        public void Names_hold_bare_words_and_quoted_names_but_not_strings()
        {
            var statement = Split("select `a``b`, \"f\", 'str', Word from t")[0];

            Assert.Contains("a`b", statement.Names);
            Assert.Contains("f", statement.Names);
            Assert.Contains("word", statement.Names);
            Assert.DoesNotContain("str", statement.Names);
        }

        [Fact]
        public void A_number_after_a_dot_is_a_name_but_a_number_alone_is_not()
        {
            Assert.Contains("2024", Split("select id from t1.2024")[0].Names);
            Assert.DoesNotContain("2024", Split("select 2024")[0].Names);
        }

        [Fact]
        public void An_assignment_is_seen_outside_strings_only()
        {
            Assert.True(Split("select @a := 1")[0].HasAssignment);
            Assert.False(Split("select ':=' /* := */")[0].HasAssignment);
        }

        [Fact]
        public void The_rules_follow_the_modes_by_whole_entry()
        {
            Assert.Equal(new MySqlScriptRules(true, false, false), MySqlScriptRules.From("", false));
            Assert.Equal(new MySqlScriptRules(false, false, true), MySqlScriptRules.From("NO_BACKSLASH_ESCAPES", true));
            Assert.Equal(new MySqlScriptRules(true, true, false), MySqlScriptRules.From("ansi_quotes", false));
            Assert.Equal(new MySqlScriptRules(true, true, false), MySqlScriptRules.From("REAL_AS_FLOAT,PIPES_AS_CONCAT,ANSI_QUOTES,IGNORE_SPACE,ONLY_FULL_GROUP_BY", false));
            Assert.Equal(new MySqlScriptRules(true, false, false), MySqlScriptRules.From("NOT_ANSI_QUOTES_AT_ALL", false));
        }

        [Fact]
        public void A_statement_ended_by_a_semicolon_says_so()
        {
            Assert.Equal([true, false], Split("select 1;select 2").Select(statement => statement.EndedBySemicolon));
            Assert.Equal([false, false], Split("delimiter $$\nselect 1;$$\nselect 2").Select(statement => statement.EndedBySemicolon));
            Assert.False(Split("select 1")[0].EndedBySemicolon);
        }

        [Fact]
        public void The_last_unknown_call_is_where_its_bracket_is()
        {
            var statement = Split("/* c */ insert into t (a) values (f())")[0];

            Assert.True(statement.HasUnknownCall);
            Assert.Equal(statement.Text.IndexOf("f(", StringComparison.Ordinal) + 1, statement.LastUnknownCall);
        }

        [Fact]
        public void Without_an_unknown_call_there_is_no_place_for_it_and_it_does_not_carry_over()
        {
            Assert.Equal(-1, Split("select count(*)")[0].LastUnknownCall);
            Assert.Equal(-1, Split("select f(); select 1")[1].LastUnknownCall);
        }

        // For Edit Data's filter (MySqlFilter): a filter whose brackets match can't leave the brackets it stands in.
        [Theory]
        [InlineData("a = 1", true)]
        [InlineData("(a = f(1)) and ('(' = \")\" or `)` = 1)", true)]
        [InlineData("a = 1 -- )", true)]
        [InlineData("a = 1 /* ( */", true)]
        [InlineData("a = 1)", false)]
        [InlineData(") or (", false)]
        [InlineData("(a = 1", false)]
        [InlineData("a = 'x", false)]
        [InlineData("a = \"x", false)]
        [InlineData("`a = 1", false)]
        [InlineData("a = 1 /* x", false)]
        [InlineData("a = 1 /*! x", false)]
        public void Brackets_match_when_each_closes_after_it_opened_and_nothing_stays_open(string script, bool match)
            => Assert.Equal(match, Split(script).Single().BracketsMatch);

        [Fact]
        public void Brackets_are_counted_for_each_statement()
            => Assert.Equal([false, true], Split("select (1; select 1").Select(statement => statement.BracketsMatch));
    }
}
