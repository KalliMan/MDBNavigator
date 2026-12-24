namespace MDBNavigator.Providers.Sqlite.Tests
{
    // Texts as SQLite keeps them in sqlite_schema.
    public class SqliteDefinitionScriptTests
    {
        private const string NotReadable =
            "-- Shown as a comment: the app can't read this text as one statement for each object. Read it before you run it with another program.\n";

        private const string ChangedByEditor =
            "-- Shown as a comment: it has a special line break inside (such as a carriage return alone), which the editor would change. Then it could do something else.\n";

        private const string MixedInQuotes =
            "-- Shown as a comment: it has both kinds of line breaks, and one inside quotes. The editor makes them all one kind, which would change what is in the quotes.\n";

        private const string NotDecoded = "-- Shown as a comment: it has characters the app can't read.\n";

        private static void AssertIsComment(string reason, string script)
        {
            Assert.StartsWith(reason, script);
            Assert.All(script.TrimEnd('\n').Split('\n', '\r', (char)0x2028, (char)0x2029), line => Assert.StartsWith("-- ", line));
        }

        [Theory]
        [InlineData("CREATE TABLE t(a)", "CREATE TABLE t(a);")]
        [InlineData("CREATE TABLE t(a -- note\n)", "CREATE TABLE t(a -- note\n);")]
        [InlineData("CREATE TABLE t(a int) strict -- tail\n", "CREATE TABLE t(a int) strict -- tail\n;")]
        [InlineData("CREATE VIEW v as select 1 -- it's; not over", "CREATE VIEW v as select 1 -- it's; not over\n;")]
        [InlineData("CREATE VIEW v as select 1 /* never closed", "CREATE VIEW v as select 1 /* never closed */;")]
        [InlineData("CREATE VIEW v as select ';' as [a;b], \"c;d\" /* ; */", "CREATE VIEW v as select ';' as [a;b], \"c;d\" /* ; */;")]
        [InlineData("CREATE TABLE \"trigger\"(a)", "CREATE TABLE \"trigger\"(a);")]
        [InlineData("CREATE TRIGGER r after insert on t begin select 1; select 2; -- c\n end", "CREATE TRIGGER r after insert on t begin select 1; select 2; -- c\n end;")]
        [InlineData("CREATE TABLE t(\r\n a,\r\n b)", "CREATE TABLE t(\r\n a,\r\n b);")]
        public void A_text_gets_its_semicolon_where_it_counts(string text, string expected)
        {
            Assert.Equal(expected, SqliteDefinitionScript.Statement(text));
        }

        // The first can't come from a file: SQLite refuses one with such a text ("malformed database schema"). The check doesn't rely on that.
        [Theory]
        [InlineData("CREATE VIEW v as select 1; DROP TABLE t")]
        // SQLite's parser takes a vertical tab after a space as white space, its sqlite3_complete doesn't: the END is never found.
        [InlineData("CREATE TRIGGER r after insert on t begin select 1; \vend")]
        [InlineData("CREATE VIEW v as select '\0'")]
        public void A_text_that_would_run_as_something_else_is_a_comment(string text)
        {
            Assert.Null(SqliteDefinitionScript.Statement(text));
            AssertIsComment(NotReadable, SqliteDefinitionScript.Table(["CREATE TABLE t(a)", text], false));
            AssertIsComment(NotReadable, SqliteDefinitionScript.View("v", ["CREATE VIEW v as select 1", text]));
        }

        // One line for SQLite. In the editor the '\r' becomes a line break, and the comment ends there: a column more, all rows instead of
        // none, a trigger that deletes. 0x2028 and 0x2029 are what the editor offers to delete.
        [Theory]
        [InlineData("CREATE TABLE t(a -- one\r, b\n)")]
        [InlineData("CREATE VIEW v as select 1 where 0 -- a\r or 1")]
        [InlineData("CREATE TRIGGER r after insert on t begin select 1; -- a\r delete from t;\n end")]
        [InlineData("CREATE TABLE \"a\rb\"(a)")]
        [InlineData("CREATE TABLE t(a)\r\r\n strict")]
        [InlineData("CREATE VIEW v as select 1 /*{0x2028}*/")]
        [InlineData("CREATE VIEW v as select 1 /*{0x2029}*/")]
        public void A_text_that_the_editor_would_change_is_a_comment(string text)
        {
            text = text.Replace("{0x2028}", $"{(char)0x2028}").Replace("{0x2029}", $"{(char)0x2029}");

            AssertIsComment(ChangedByEditor, SqliteDefinitionScript.Table(["CREATE TABLE t(a)", text], false));
            AssertIsComment(ChangedByEditor, SqliteDefinitionScript.View("v", ["CREATE VIEW v as select 1", text]));
            AssertIsComment(ChangedByEditor, SqliteDefinitionScript.Checked(text + ";"));
        }

        // The editor makes all line breaks the same: with both kinds, this would drop and make "a\r\nb".
        [Fact]
        public void A_view_whose_name_the_editor_would_change_is_a_comment()
        {
            AssertIsComment(MixedInQuotes, SqliteDefinitionScript.View("a\nb", ["CREATE VIEW \"a\nb\" as\r\nselect\r\n1"]));
            // Every break is \r\n, so the script is of one kind.
            Assert.Contains("\r\nDROP VIEW IF EXISTS \"a\r\nb\";\r\n", SqliteDefinitionScript.View("a\r\nb", ["CREATE VIEW \"a\r\nb\" as select 1"]));
            Assert.Contains("\nDROP VIEW IF EXISTS \"a\nb\";\n", SqliteDefinitionScript.View("a\nb", ["CREATE VIEW \"a\nb\" as\nselect 1"]));
        }

        // As Monaco does it: every line break becomes the kind that more than half of them are.
        internal static string AsEditor(string script)
        {
            var all = script.Count(c => c == '\n');
            var withReturn = script.Split("\r\n").Length - 1;
            return script.Replace("\r\n", "\n").Replace("\n", withReturn * 2 > all ? "\r\n" : "\n");
        }

        // The literal, the other table's name and the default would each come out of the editor as something else.
        [Theory]
        [InlineData("CREATE VIEW v as\nselect\n'x\r\ny'\n")]
        [InlineData("CREATE VIEW v as\r\nselect\r\n'x\ny'\r\n,\r\n1,\n2")]
        [InlineData("CREATE TRIGGER r after insert on t begin\n delete from \"x\r\ny\";\n\n end")]
        [InlineData("CREATE TABLE u(a default 'x\r\ny',\n b,\n c)")]
        [InlineData("CREATE TABLE u(a [x\ny] default 1,\r\n b)")]
        public void Both_kinds_of_line_breaks_with_one_in_quotes_is_a_comment(string text)
        {
            AssertIsComment(MixedInQuotes, AsEditor(SqliteDefinitionScript.Table(["CREATE TABLE t(a)", text], false)));
            AssertIsComment(MixedInQuotes, AsEditor(SqliteDefinitionScript.View("v", ["CREATE VIEW v as select 1", text])));
        }

        // Outside quotes a line break of either kind does the same.
        [Theory]
        [InlineData("CREATE TABLE t(a, -- it's\r\n b)\n-- [")]
        [InlineData("CREATE TABLE t(a /* ' \r\n */,\n b)")]
        [InlineData("CREATE TABLE t(a default 'x',\r\n b,\n c)")]
        public void Both_kinds_outside_quotes_still_run(string text)
        {
            Assert.StartsWith("CREATE TABLE", SqliteDefinitionScript.Table([text], false));
        }

        // The app's own lines are written like the file's, so the editor has nothing to change.
        [Fact]
        public void A_text_with_only_crlf_gets_the_same_around_it()
        {
            var table = SqliteDefinitionScript.Table(["CREATE TABLE t(a default 'x\r\ny') -- c", "CREATE INDEX i on t(a)"], false);
            var view = SqliteDefinitionScript.View("v", ["CREATE VIEW v as\r\nselect 'x\r\ny'"]);

            Assert.Equal("CREATE TABLE t(a default 'x\r\ny') -- c\r\n;\r\n\r\nCREATE INDEX i on t(a);\r\n", table);
            Assert.Equal(table, AsEditor(table));
            Assert.Equal(view, AsEditor(view));
            Assert.EndsWith("\r\nBEGIN;\r\nDROP VIEW IF EXISTS \"v\";\r\n\r\nCREATE VIEW v as\r\nselect 'x\r\ny';\r\n\r\nCOMMIT;\r\n", view);
        }

        [Fact]
        public void Characters_the_app_could_not_read_make_a_comment()
        {
            var lost = $"'{(char)0xFFFD}'";

            AssertIsComment(NotDecoded, SqliteDefinitionScript.Table([$"CREATE TABLE t(a default {lost})"], false));
            AssertIsComment(NotDecoded, SqliteDefinitionScript.View("v", [$"CREATE VIEW v as select {lost}"]));
            AssertIsComment(NotDecoded, SqliteDefinitionScript.View(lost, ["CREATE VIEW v as select 1"]));
            AssertIsComment(NotDecoded, SqliteDefinitionScript.Checked($"INSERT INTO t VALUES ({lost});"));
        }

        [Fact]
        public void An_unclosed_comment_is_closed_only_where_there_is_one()
        {
            Assert.Null(SqliteDefinitionScript.Statement(""));
            Assert.Null(SqliteDefinitionScript.Statement("CREATE VIEW v as select '"));
        }

        [Theory]
        [InlineData("DROP TABLE \"a;\nb\";", true)]
        [InlineData("DROP TABLE \"a\r\nb\";", false)]
        public void A_statement_of_the_apps_own_is_checked_too(string statement, bool runs)
        {
            if (runs)
            {
                Assert.Equal(statement, SqliteDefinitionScript.Checked(statement));
            }
            else
            {
                AssertIsComment(ChangedByEditor, SqliteDefinitionScript.Checked(statement));
            }
            AssertIsComment(NotReadable, SqliteDefinitionScript.Checked("DROP TABLE a; DROP TABLE b;"));
        }

        [Fact]
        public void A_table_has_its_indexes_and_triggers_behind_it()
        {
            Assert.Equal("CREATE TABLE t(a);\n\nCREATE INDEX i on t(a) -- tail\n;\n\nCREATE TRIGGER r after insert on t begin select 1; end;\n",
                SqliteDefinitionScript.Table(["CREATE TABLE t(a)", "CREATE INDEX i on t(a) -- tail\n", "CREATE TRIGGER r after insert on t begin select 1; end"], false));
        }

        [Fact]
        public void A_view_is_replaced_in_a_transaction()
        {
            Assert.Equal("-- SQLite can't replace a view, so this drops it and makes it again: both or neither. If the new one fails, the old one stays.\n"
                + "-- To make a view with another name, delete the DROP line, or the old view is gone.\n"
                + "-- Then also give every trigger a new name, and put the new view's name after its ON.\n"
                + "BEGIN;\nDROP VIEW IF EXISTS \"a\"\"b\";\n\nCREATE VIEW \"a\"\"b\" as select 1;\n\nCREATE TRIGGER r instead of insert on \"a\"\"b\" begin select 1; end;\n\nCOMMIT;\n",
                SqliteDefinitionScript.View("a\"b", ["CREATE VIEW \"a\"\"b\" as select 1", "CREATE TRIGGER r instead of insert on \"a\"\"b\" begin select 1; end"]));
        }

        [Fact]
        public void A_view_without_triggers_has_no_word_about_them()
        {
            Assert.DoesNotContain("trigger", SqliteDefinitionScript.View("v", ["CREATE VIEW v as select 1"]));
        }

        [Fact]
        public void What_SQLite_or_the_app_refuses_says_so()
        {
            Assert.Equal("-- SQLite makes this table itself, and refuses this statement.\n-- CREATE TABLE 'f_data'(id INTEGER PRIMARY KEY,\n--  block BLOB);\n",
                SqliteDefinitionScript.Table(["CREATE TABLE 'f_data'(id INTEGER PRIMARY KEY,\n block BLOB)"], true));
            Assert.Equal("-- This app doesn't make virtual tables: run this with another program.\nCREATE VIRTUAL TABLE f using fts5(a);\n",
                SqliteDefinitionScript.Table(["CREATE VIRTUAL TABLE f using fts5(a)"], false));
            Assert.StartsWith("-- This app doesn't make virtual tables", SqliteDefinitionScript.Table(["CREATE  VIRTUAL\n\tTABLE f using fts5(a)"], false));
        }

        [Theory]
        [InlineData(null, "NULL")]
        [InlineData("null", "null")]
        [InlineData("-1", "-1")]
        [InlineData("1e3", "1e3")]
        [InlineData("0x10", "0x10")]
        [InlineData("'x''y'", "'x''y'")]
        [InlineData("x'00ff'", "x'00ff'")]
        [InlineData("current_timestamp", "current_timestamp")]
        [InlineData("True", "True")]
        [InlineData("datetime('now')", "datetime('now')")]
        [InlineData("1 /* c */ + 2", "1 /* c */ + 2")]
        [InlineData("1 -- c", "1 -- c\n")]
        [InlineData("abc", "'abc'")]
        [InlineData("é漢", "'é漢'")]
        [InlineData("\"it's \"\"x\"\"\"", "'it''s \"x\"'")]
        [InlineData("`b``t`", "'b`t'")]
        [InlineData("[b r]", "'b r'")]
        [InlineData("\"a\" || \"b\"", "\"a\" || \"b\"")]
        [InlineData("[a] || [b]", "[a] || [b]")]
        public void A_default_becomes_a_value(string? text, string expected)
        {
            Assert.Equal(expected, SqliteDefinitionScript.Default(text));
        }
    }
}
