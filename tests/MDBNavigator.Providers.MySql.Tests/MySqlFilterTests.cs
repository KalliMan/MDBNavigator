namespace MDBNavigator.Providers.MySql.Tests
{
    // What the Edit Data tab's filter may be. Each refusal was also tried on MySQL 8.4, 9.7 and MariaDB
    // 11.8 through the editor: what is let through here stays inside WHERE ( … ).
    public class MySqlFilterTests
    {
        private static readonly MySqlScriptRules MySql = new(BackslashEscapes: true, AnsiQuotes: false, IsMariaDb: false);
        private static readonly MySqlScriptRules NoBackslashEscapes = new(BackslashEscapes: false, AnsiQuotes: false, IsMariaDb: false);
        private static readonly MySqlScriptRules AnsiQuotes = new(BackslashEscapes: true, AnsiQuotes: true, IsMariaDb: false);
        private static readonly MySqlScriptRules MariaDb = new(BackslashEscapes: true, AnsiQuotes: false, IsMariaDb: true);

        [Theory]
        [InlineData("id = 1")]
        [InlineData("v = 'a;b'")]
        [InlineData("v = 'it''s' and (a or (b))")]
        [InlineData("v = \"a;)\"")]
        [InlineData("`we;ird)` = 1")]
        [InlineData("id > 1 -- the end")]
        [InlineData("id > 1 # the end")]
        [InlineData("/* first */ id = 2")]
        [InlineData("id = 2 /* last */")]
        [InlineData("v = 'a\\';' or 1 = 1")]
        public void A_condition_is_taken(string filter) => Assert.Null(MySqlFilter.Problem(filter, MySql));

        [Theory]
        [InlineData("id = 1; delete from t")]
        [InlineData("id = 1;")]
        [InlineData("id = 1 ; -- x")]
        public void A_semicolon_is_refused(string filter) => Assert.Equal(MySqlFilter.SemicolonMessage, MySqlFilter.Problem(filter, MySql));

        [Theory]
        [InlineData("id = 1) or (1 = 1")]
        [InlineData("id = 1) union select 1, 2 -- ")]
        [InlineData("(id = 1")]
        [InlineData("id = 1 /* open")]
        [InlineData("v = 'open")]
        [InlineData("v = \"open")]
        [InlineData("`open = 1")]
        public void Brackets_quotes_and_comments_must_close(string filter) => Assert.Equal(MySqlFilter.BracketsMessage, MySqlFilter.Problem(filter, MySql));

        // Without backslash escapes 'a\' is a whole string, and what follows is outside it.
        [Fact]
        public void The_sessions_backslash_rule_decides()
        {
            Assert.Null(MySqlFilter.Problem("v = 'a\\';' or 1 = 1", MySql));
            Assert.Equal(MySqlFilter.SemicolonMessage, MySqlFilter.Problem("v = 'a\\';' or 1 = 1", NoBackslashEscapes));
            Assert.Equal(MySqlFilter.BracketsMessage, MySqlFilter.Problem("v = 'a\\'", MySql));
            Assert.Null(MySqlFilter.Problem("v = 'a\\'", NoBackslashEscapes));
        }

        // With ANSI_QUOTES "…" is a name; either way a ; inside it is no end.
        [Fact]
        public void Double_quotes_close_in_both_modes()
        {
            Assert.Null(MySqlFilter.Problem("\"a;b\" = 1", AnsiQuotes));
            Assert.Equal(MySqlFilter.BracketsMessage, MySqlFilter.Problem("\"a = 1", AnsiQuotes));
        }

        [Theory]
        [InlineData("/*!50000 1 = 1 */")]
        [InlineData("id = 1 /*! ) or (1 = 1 */")]
        [InlineData("/*!99999 x */ 1 = 1")]
        public void An_executable_comment_is_refused(string filter) => Assert.Equal(MySqlFilter.ExecutableCommentMessage, MySqlFilter.Problem(filter, MySql));

        [Fact]
        public void A_MariaDB_executable_comment_is_refused_on_MariaDB()
            => Assert.Equal(MySqlFilter.ExecutableCommentMessage, MySqlFilter.Problem("/*M! 1 = 1 */ id = 1", MariaDb));

        [Theory]
        [InlineData("-- only")]
        [InlineData("/* only */")]
        [InlineData("# only")]
        public void Only_a_comment_is_refused(string filter) => Assert.Equal(MySqlFilter.OnlyCommentMessage, MySqlFilter.Problem(filter, MySql));

        [Theory]
        [InlineData("delimiter $$\nid = 1")]
        [InlineData("DELIMITER ;;\nid = 1;;")]
        [InlineData("delimiter")]
        [InlineData("delimiter = 1")]
        public void A_delimiter_line_is_refused(string filter) => Assert.Equal(MySqlFilter.DelimiterMessage, MySqlFilter.Problem(filter, MySql));

        [Fact]
        public void A_NUL_is_refused() => Assert.Equal(MySqlFilter.NulMessage, MySqlFilter.Problem("v = 'a\0'", MySql));
    }
}
