using System.Text;

namespace MDBNavigator.Providers.MySql.Tests
{
    // Where a syntax error is in a statement: found by the text the server quotes (plan 2.10c, decision 2). The messages are the
    // ones MySQL 8.4 and MariaDB 11.8 gave for these statements.
    public class MySqlErrorPlaceTests
    {
        private static readonly MySqlScriptRules Rules = new(BackslashEscapes: true, AnsiQuotes: false, IsMariaDb: false);

        // 100 times x, and 60 times 漢.
        private static readonly string X = new('x', 100);
        private static readonly string Han = new('漢', 60);

        private static string N(string text, int line) => "You have an error in your SQL syntax; check the manual that corresponds to your MySQL server "
            + $"version for the right syntax to use near '{text}' at line {line}";

        private static MySqlStatement First(string script) => MySqlScriptSplitter.Split(script, Rules)[0];

        // MySQL cuts the text at 80 bytes; MariaDB after the last whole character within 77 bytes, and adds "...".
        private static string MySqlCut(string rest) => rest[..80];

        private static string MariaDbCut(string rest)
        {
            var kept = new StringBuilder();
            foreach (var character in rest)
            {
                if (Encoding.UTF8.GetByteCount(kept.ToString() + character) > 77)
                {
                    break;
                }
                kept.Append(character);
            }
            return kept + "...";
        }

        [Fact]
        public void A_word_in_the_second_line_is_found_by_its_text()
        {
            var statement = First("select *\r\n  frm t");

            Assert.Equal(statement.Text.IndexOf("frm", StringComparison.Ordinal), MySqlErrorPlace.IndexIn(statement, N("frm t", 2)));
        }

        // The server writes a character outside the BMP as one question mark.
        [Fact]
        public void An_emoji_counts_as_one_character()
        {
            var statement = First("select '😀', 1 fro t 😀x '😀'");

            Assert.Equal(statement.Text.IndexOf("t 😀x", StringComparison.Ordinal), MySqlErrorPlace.IndexIn(statement, N("t ?x '?'", 1)));
        }

        [Fact]
        public void An_escaped_quote_does_not_confuse_it()
        {
            var statement = First("select 'it\\'s' frm t y");

            Assert.Equal(statement.Text.IndexOf("t y", StringComparison.Ordinal), MySqlErrorPlace.IndexIn(statement, N("t y", 1)));
        }

        [Fact]
        public void An_empty_text_is_the_end_of_the_statement()
        {
            var statement = First("select 1 +");

            Assert.Equal(statement.Text.Length, MySqlErrorPlace.IndexIn(statement, N("", 1)));
        }

        // The servers drop semicolons and blanks at the end before they read the text.
        [Fact]
        public void The_semicolon_at_the_end_is_not_part_of_the_text()
        {
            var statement = First("DELIMITER $$\nselect * frm t;\n$$\n");

            Assert.Equal("select * frm t;", statement.Text);
            Assert.Equal(9, MySqlErrorPlace.IndexIn(statement, N("frm t", 1)));
        }

        [Fact]
        public void Several_semicolons_and_blanks_at_the_end_are_dropped()
        {
            var statement = First("DELIMITER $$\nselect 1 + ;;\n ");

            Assert.Equal(10, MySqlErrorPlace.IndexIn(statement, N("", 1)));
        }

        [Fact]
        public void A_mistake_in_a_procedures_body_is_found_in_it()
        {
            var statement = First("DELIMITER //\ncreate procedure p()\nbegin\n  selec 2;\nend;\n//");

            Assert.Equal(statement.Text.IndexOf("2;", StringComparison.Ordinal), MySqlErrorPlace.IndexIn(statement, N("2;\nend", 3)));
        }

        [Fact]
        public void A_long_text_cut_by_MySQL_is_found_by_its_beginning()
        {
            var statement = First("select *\nfrm t where b = '" + X + "'");
            var rest = statement.Text[statement.Text.IndexOf("frm", StringComparison.Ordinal)..];

            Assert.Equal(statement.Text.IndexOf("frm", StringComparison.Ordinal), MySqlErrorPlace.IndexIn(statement, N(MySqlCut(rest), 2)));
            Assert.Equal(statement.Text.IndexOf("frm", StringComparison.Ordinal), MySqlErrorPlace.IndexIn(statement, N(MariaDbCut(rest), 2)));
        }

        // Of 80, 78 and 79 bytes.
        [Theory]
        [InlineData("frm t where")]
        [InlineData("frm at where")]
        [InlineData("frm aat where")]
        public void A_text_cut_by_MariaDB_within_a_character_boundary_is_found(string head)
        {
            var statement = First($"select * {head} b = '{Han}'");
            var at = statement.Text.IndexOf("frm", StringComparison.Ordinal);
            var near = MariaDbCut(statement.Text[at..]);

            Assert.True(Encoding.UTF8.GetByteCount(near) is >= 78 and <= 80);
            Assert.Equal(at, MySqlErrorPlace.IndexIn(statement, N(near, 1)));
        }

        // The same cut text twice: the line is no help, so there is no place.
        [Fact]
        public void A_cut_text_that_occurs_twice_has_no_place()
        {
            var statement = First("select 1 as frm,\n 2 x y '" + X + "',\n 2 x y '" + X + "'");
            var rest = statement.Text[statement.Text.IndexOf("y '", StringComparison.Ordinal)..];

            Assert.Null(MySqlErrorPlace.IndexIn(statement, N(MySqlCut(rest), 2)));
        }

        [Fact]
        public void A_NUL_character_gives_no_place()
        {
            var statement = First("select 1 frm\0 t");

            Assert.Null(MySqlErrorPlace.IndexIn(statement, N("", 1)));
        }

        [Theory]
        [InlineData("prepare s from @q")]
        [InlineData("execute immediate @q")]
        [InlineData("call p()")]
        [InlineData("set statement max_statement_time=10 for call p()")]
        [InlineData("signal sqlstate '45000'")]
        public void A_statement_that_runs_other_text_gives_no_place(string sql)
        {
            Assert.Null(MySqlErrorPlace.IndexIn(First(sql), N("", 1)));
        }

        // The text is from a prepared string, not from the script.
        [Theory]
        [InlineData("set @q = 'x frm';\nprepare s from @q", "x frm")]
        [InlineData("begin not atomic if 1 then call p(); end if; end", "")]
        [InlineData("create procedure p() begin prepare s from 'select 1 +'; end;\ncall p()", "")]
        [InlineData("create procedure p() begin prepare s from 'select 1 frm t'; end;\ncall p();\nselect * from t", "t")]
        public void Other_text_under_a_delimiter_gives_no_place(string script, string near)
        {
            var statement = First("DELIMITER $$\n" + script + "\n$$");

            Assert.Null(MySqlErrorPlace.IndexIn(statement, N(near, 1)));
        }

        // A routine's own body is full of these words, but it isn't run, so its mistake is in the script.
        [Fact]
        public void A_routines_body_with_a_call_in_it_still_has_a_place()
        {
            var statement = First("DELIMITER $$\ncreate procedure p() begin selec 1; call q(); end\n$$");

            Assert.Equal(statement.Text.IndexOf("1;", StringComparison.Ordinal), MySqlErrorPlace.IndexIn(statement, N("1; call q(); end", 1)));
        }

        [Theory]
        [InlineData("other text")]
        [InlineData("You have an error in your SQL syntax")]
        public void A_message_that_does_not_fit_gives_no_place(string message)
        {
            Assert.Null(MySqlErrorPlace.IndexIn(First("select 1 frm t"), message == "other text" ? N(message, 1) : message));
        }

        // Words in the server's language: the text is between the apostrophes, and the line is the last number.
        [Fact]
        public void The_message_of_another_language_is_read()
        {
            var statement = First("select 1 frm t");

            Assert.Equal(9, MySqlErrorPlace.IndexIn(statement, "Fehler in der SQL-Syntax bei 'frm t' in Zeile 1"));
            Assert.Equal("frm t", MySqlErrorPlace.Near("Fehler in der SQL-Syntax bei 'frm t' in Zeile 1"));
            Assert.Null(MySqlErrorPlace.Near("Table 'a.b' doesn't exist"));
        }
    }
}
