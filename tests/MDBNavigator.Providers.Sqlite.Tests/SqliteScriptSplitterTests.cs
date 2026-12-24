using MDBNavigator.Providers.Abstractions;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public class SqliteScriptSplitterTests
    {
        private static string[] Texts(string script) => SqliteScriptSplitter.Split(script).Select(statement => statement.Text).ToArray();

        [Theory]
        [InlineData("select 1; select 2", new[] { "select 1", "select 2" })]
        [InlineData("select 1;;; ;select 2;", new[] { "select 1", "select 2" })]
        [InlineData("select 'a;''b;'; select \"c;d\"; select `e;f`; select [g;h]", new[] { "select 'a;''b;'", "select \"c;d\"", "select `e;f`", "select [g;h]" })]
        [InlineData("select 1 -- a; b\n + 1; /* c; d */ select 2", new[] { "select 1 -- a; b\n + 1", "/* c; d */ select 2" })]
        [InlineData("-- only\n/* comments */ ;", new string[0])]
        [InlineData("select 1; -- the end", new[] { "select 1" })]
        [InlineData("  \n\t ", new string[0])]
        // White space is SQLite's own: a no-break space is a statement, which SQLite then refuses. A byte order mark at the start is nothing.
        [InlineData("select 1;\u00a0", new[] { "select 1", "\u00a0" })]
        [InlineData("\ufeffselect 1; select 2", new[] { "select 1", "select 2" })]
        // SQLite skips one wherever a word could begin, so there it hides neither the statement's first word nor its trigger.
        [InlineData("select 1;\uFEFFcreate trigger t after insert on x begin select 1; end; \uFEFF ;/* c */\uFEFF\uFEFFdrop table t", new[] { "select 1", "create trigger t after insert on x begin select 1; end", "/* c */\uFEFF\uFEFFdrop table t" })]
        // What is never closed goes on to the end.
        [InlineData("select 'a; select 2", new[] { "select 'a; select 2" })]
        [InlineData("select 1; /* a; select 2", new[] { "select 1" })]
        // CREATE TRIGGER ends at "END;" only.
        [InlineData("create trigger t after insert on x begin select 1; select case when 1 then 2 end; end; select 3",
            new[] { "create trigger t after insert on x begin select 1; select case when 1 then 2 end; end", "select 3" })]
        [InlineData("CREATE TEMP /* c */ TRIGGER t after insert on x begin select 1;\n-- c\nEND\n; select 3",
            new[] { "CREATE TEMP /* c */ TRIGGER t after insert on x begin select 1;\n-- c\nEND", "select 3" })]
        [InlineData("explain query plan create temporary trigger t after insert on x begin select 1; end; select 3",
            new[] { "explain query plan create temporary trigger t after insert on x begin select 1; end", "select 3" })]
        [InlineData("create trigger t after insert on x begin select 1; select 2", new[] { "create trigger t after insert on x begin select 1; select 2" })]
        // Not a trigger, and a transaction's END.
        [InlineData("create table \"trigger\"(a); begin; select 1; end; select 2", new[] { "create table \"trigger\"(a)", "begin", "select 1", "end", "select 2" })]
        public void Splits_where_a_statement_ends(string script, string[] expected) => Assert.Equal(expected, Texts(script));

        [Fact]
        public void Each_statement_knows_its_place()
        {
            const string script = "\n-- first\n  select 1;\r\nselect\n2; /* a\nb */ update t set x = 1";
            var statements = SqliteScriptSplitter.Split(script);
            Assert.Equal([3, 4, 6], statements.Select(statement => statement.Line));
            Assert.Equal(["SELECT", "SELECT", "UPDATE"], statements.Select(statement => statement.FirstWord));
            Assert.All(statements, statement => Assert.Equal(statement.Text, script.Substring(statement.Offset, statement.Text.Length)));
        }

        [Fact]
        public void A_byte_order_mark_is_not_part_of_the_first_word()
            => Assert.Equal(["CREATE", "ALTER", "INSERT"], SqliteScriptSplitter.Split("\uFEFFcreate table t(x);\uFEFF \uFEFFalter table t rename to u;/**/\uFEFFinsert into u values (1)").Select(statement => statement.FirstWord));

        [Fact]
        public void A_zero_character_is_refused()
            => Assert.Equal(SqliteScriptSplitter.ZeroCharacter, Assert.Throws<InvalidScriptException>(() => SqliteScriptSplitter.Split("select 1\0; drop table t")).Message);

        // Random scripts from the pieces that matter: up to each place where a statement ends, SQLite must call the text complete, and
        // nowhere before.
        [Fact]
        public void Agrees_with_SQLites_own_rule()
        {
            Batteries_V2.Init();
            string[] pieces = [";", ";", ";", " ", "\n", "\t", "\f", "create", "CREATE", "temp", "temporary", "trigger", "end", "END", "explain", "begin", "select",
                "x1", "$a", "é", "1", "'", "'a;'", "\"", "\"b;\"", "`c;`", "[d;]", "[", "/*", "*/", "/* e; */", "--", "-- f;\n", "/", "-", "*", "(", ")", ","];
            var random = new Random(1);
            for (var run = 0; run < 20_000; run++)
            {
                var script = string.Concat(Enumerable.Range(0, random.Next(1, 25)).Select(_ => pieces[random.Next(pieces.Length)] + (random.Next(3) == 0 ? "" : " ")));
                var ends = new List<string>();
                var start = 0;
                for (var i = 0; i < script.Length; i++)
                {
                    if (script[i] == ';' && raw.sqlite3_complete(script[start..(i + 1)]) == 1)
                    {
                        ends.Add(script[start..i]);
                        start = i + 1;
                    }
                }
                // Behind the last end there is a statement if a semicolon, or an open quote closed, would complete one.
                var statements = SqliteScriptSplitter.Split(script);
                var expected = ends.Where(HasToken).Select(text => text.Trim(' ', '\n', '\t', '\f')).ToList();
                Assert.Equal(expected, statements.Take(expected.Count).Select(statement => statement.Text));
                Assert.InRange(statements.Count, expected.Count, expected.Count + 1);
            }

            // Whether there is anything but comments: SQLite calls a text without a token incomplete, also with "x;" in front of it.
            static bool HasToken(string text) => SqliteScriptSplitter.Split(text).Count > 0;
        }

        // 10 MB with a semicolon in every third character, in one statement: calling sqlite3_complete for each would take hours.
        [Fact]
        public void A_long_statement_takes_no_time()
        {
            var script = "select '" + string.Concat(Enumerable.Repeat("a; ", 3_500_000)) + "'; select 2";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.Equal(2, SqliteScriptSplitter.Split(script).Count);
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 60);
        }
    }
}
