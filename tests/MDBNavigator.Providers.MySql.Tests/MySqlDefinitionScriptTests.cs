namespace MDBNavigator.Providers.MySql.Tests
{
    // Texts as the servers return them (MySQL 8.4 and MariaDB 11.8).
    public class MySqlDefinitionScriptTests
    {
        private const string Mode = "STRICT_TRANS_TABLES,NO_ENGINE_SUBSTITUTION";
        private const string OtherUser = "-- Its DEFINER is another user, so only an administrator may run this. Without the DEFINER clause you become the owner.\n";
        private const string AsComment = "-- Shown as a comment: the app can't run this text safely, because its quotes follow another sql_mode than this server's sessions have.\n"
            + "-- Read it before you run it with another client.\n";
        private const string DropFirst = "-- MySQL can't replace it: in the same database, drop it first. That also removes the privileges given on it,\n"
            + "-- and if the CREATE then fails, it is gone.\n";
        // What every routine's script has around it: its own mode, then the old one back.
        private const string SetMode = $"SET @old_sql_mode = @@sql_mode, sql_mode = '{Mode}';\n";
        private const string RestoreMode = "SET sql_mode = @old_sql_mode;\n";

        private static string Build(MySqlDefinition definition, bool isMariaDb = false, string mode = Mode, string user = "app@%")
            => MySqlDefinitionScript.Build([definition], new MySqlSession(user, mode, isMariaDb));

        private static MySqlDefinition Procedure(string body, string mode = Mode, string name = "p", string clause = "CREATE DEFINER=`app`@`%` PROCEDURE `p`()\n")
            => new(MySqlObjectKind.Procedure, name, clause + body, mode);

        private static MySqlDefinition Table(string text) => new(MySqlObjectKind.Table, "t", text);

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_table_is_the_servers_text(bool isMariaDb)
        {
            Assert.Equal("CREATE TABLE `t` (\n  `a` int\n);\n", Build(Table("CREATE TABLE `t` (\n  `a` int\n)"), isMariaDb));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_view_can_be_replaced(bool isMariaDb)
        {
            var view = new MySqlDefinition(MySqlObjectKind.View, "v", "CREATE ALGORITHM=UNDEFINED DEFINER=`app`@`%` SQL SECURITY DEFINER VIEW `v` AS select 1 AS `a`");

            Assert.Equal("CREATE OR REPLACE ALGORITHM=UNDEFINED DEFINER=`app`@`%` SQL SECURITY DEFINER VIEW `v` AS select 1 AS `a`;\n", Build(view, isMariaDb));
        }

        [Fact]
        public void A_routine_of_MariaDB_can_be_replaced()
        {
            Assert.Equal(SetMode + "DELIMITER $$\nCREATE OR REPLACE DEFINER=`app`@`%` PROCEDURE `p`()\nbegin select 1; end\n$$\nDELIMITER ;\n" + RestoreMode,
                Build(Procedure("begin select 1; end"), isMariaDb: true));
        }

        [Fact]
        public void A_routine_of_MySQL_has_to_be_dropped_first()
        {
            Assert.Equal(DropFirst + "-- DROP PROCEDURE IF EXISTS `p`;\n"
                + SetMode + "DELIMITER $$\nCREATE DEFINER=`app`@`%` PROCEDURE `p`()\nbegin select 1; end\n$$\nDELIMITER ;\n" + RestoreMode,
                Build(Procedure("begin select 1; end")));
        }

        // Uncommented, the statement must name this object and no other.
        [Fact]
        public void A_name_that_would_leave_the_comment_gets_no_DROP()
        {
            var script = Build(Procedure("select 1", name: "a\nDROP TABLE t; -- "));

            Assert.StartsWith(DropFirst + SetMode + "DELIMITER $$\n", script);
        }

        // The script may run on a server whose sessions have another mode, where the routine would behave differently, so a routine
        // says its mode also when the session's is the same. A table and a view don't (A_table_is_the_servers_text).
        [Theory]
        [InlineData(Mode, Mode)]
        [InlineData("", "")]
        [InlineData("PIPES_AS_CONCAT", "STRICT_TRANS_TABLES")]
        public void A_routine_always_says_its_mode(string routineMode, string sessionMode)
        {
            foreach (var kind in new[] { MySqlObjectKind.Procedure, MySqlObjectKind.Function })
            {
                var definition = new MySqlDefinition(kind, "p", $"CREATE DEFINER=`app`@`%` {kind.ToString().ToUpperInvariant()} `p`() RETURN 1", routineMode);

                var script = Build(definition, isMariaDb: true, mode: sessionMode);

                Assert.StartsWith($"SET @old_sql_mode = @@sql_mode, sql_mode = '{routineMode}';\nDELIMITER $$\n", script);
                Assert.EndsWith("\n$$\nDELIMITER ;\nSET sql_mode = @old_sql_mode;\n", script);
            }
        }

        [Fact]
        public void A_table_and_a_view_say_a_mode_only_when_they_need_another_one()
        {
            Assert.DoesNotContain("sql_mode", Build(Table("CREATE TABLE `t` (\n  `a` int\n)")));
            Assert.DoesNotContain("sql_mode", Build(new MySqlDefinition(MySqlObjectKind.View, "v", "CREATE VIEW `v` AS select 1 AS `a`")));
        }

        // What the script leaves out, in SQL Server's words. The names are the server's, so one can't end the comment.
        [Fact]
        public void A_tables_triggers_are_named()
        {
            var table = Table("CREATE TABLE `t` (\n  `a` int\n)") with { Triggers = ["b", "a`c"] };

            Assert.Equal("-- The table has more than this script makes: triggers `b`, `a``c`.\nCREATE TABLE `t` (\n  `a` int\n);\n", Build(table));
        }

        [Fact]
        public void A_trigger_name_cannot_end_the_comment()
        {
            var table = Table("CREATE TABLE `t` (\n  `a` int\n)") with { Triggers = ["x`\nDROP TABLE t; -- \r\u2028y"] };

            var script = Build(table);

            Assert.Equal("-- The table has more than this script makes: triggers `x`` DROP TABLE t; --   y`.\nCREATE TABLE `t` (\n  `a` int\n);\n", script);
            Assert.Single(MySqlScriptSplitter.Split(script, MySqlScriptRules.From(Mode, false)));
        }

        [Fact]
        public void A_table_without_triggers_says_nothing_about_them()
        {
            Assert.DoesNotContain("triggers", Build(Table("CREATE TABLE `t` (\n  `a` int\n)") with { Triggers = null }));
            Assert.DoesNotContain("triggers", Build(Table("CREATE TABLE `t` (\n  `a` int\n)") with { Triggers = [] }));
        }

        [Fact]
        public void A_comment_at_the_end_of_a_body_does_not_take_the_delimiter_with_it()
        {
            Assert.Contains("\nselect 1 -- tail\n$$\nDELIMITER ;\n", Build(Procedure("select 1 -- tail")));
        }

        [Theory]
        [InlineData("select 1", "$$")]
        [InlineData("select '$$'", "$1$")]
        [InlineData("select '$$', '$1$' -- $2$", "$3$")]
        public void The_delimiter_is_not_in_the_text(string body, string expected)
        {
            Assert.Equal(expected, MySqlDefinitionScript.DelimiterFor(body));
            Assert.Contains($"DELIMITER {expected}\n", Build(Procedure(body)));
        }

        [Theory]
        [InlineData("app@%", "`app`@`%`", false)]
        [InlineData("app@%", "\"app\"@\"%\"", false)]
        [InlineData("a`b@c@localhost", "`a``b@c`@`localhost`", false)]
        [InlineData("app@%", "`app`@`localhost`", true)]
        [InlineData("app@%", "`root`@`%`", true)]
        [InlineData("app@%", "``@`%`", true)]
        public void Another_owner_is_said(string user, string definer, bool said)
        {
            var script = Build(Procedure("select 1", clause: $"CREATE DEFINER={definer} PROCEDURE `p`()\n"), isMariaDb: true, user: user);

            Assert.Equal(said, script.Contains(OtherUser));
        }

        [Fact]
        public void A_table_has_no_owner()
        {
            Assert.DoesNotContain(OtherUser, Build(Table("CREATE TABLE `t` (\n  `a` int COMMENT 'the DEFINER=`x`@`y` clause'\n)")));
        }

        [Fact]
        public void A_routine_keeps_the_mode_it_was_made_with()
        {
            var script = Build(Procedure("begin select \"n\" from \"t\"; end", "ANSI_QUOTES", clause: "CREATE DEFINER=\"app\"@\"%\" PROCEDURE \"p\"()\n"), isMariaDb: true);

            Assert.Equal("SET @old_sql_mode = @@sql_mode, sql_mode = 'ANSI_QUOTES';\nDELIMITER $$\nCREATE OR REPLACE DEFINER=\"app\"@\"%\" PROCEDURE \"p\"()\n"
                + "begin select \"n\" from \"t\"; end\n$$\nDELIMITER ;\nSET sql_mode = @old_sql_mode;\n", script);
        }

        // The splitter reads by the server's mode, so 'C:\' would swallow the rest. The text is there, but nothing of it runs.
        [Fact]
        public void A_text_the_app_would_read_wrongly_is_a_comment()
        {
            Assert.Equal(AsComment + "-- SET @old_sql_mode = @@sql_mode, sql_mode = 'NO_BACKSLASH_ESCAPES';\n-- DELIMITER $$\n"
                + "-- CREATE OR REPLACE DEFINER=`app`@`%` PROCEDURE `p`()\n-- begin select 'C:\\'; select 2; end\n-- $$\n-- DELIMITER ;\n-- SET sql_mode = @old_sql_mode;\n",
                Build(Procedure("begin select 'C:\\'; select 2; end", "NO_BACKSLASH_ESCAPES"), isMariaDb: true));
        }

        // The splitter finds one statement here, because the delimiter isn't ';'. But without the SET line the server would read
        // the second string as a statement of its own.
        [Theory]
        [InlineData("select 'C:\\', '; DROP TABLE t; -- '", "NO_BACKSLASH_ESCAPES", true)]
        [InlineData("select 'C:\\\\\\', '; DROP TABLE t; -- '", "NO_BACKSLASH_ESCAPES", true)]
        [InlineData("select 1 as \"x\\\", '; DROP TABLE t; -- ' as \"y\"", "ANSI_QUOTES", true)]
        [InlineData("select 'C:\\\\', 'C:\\temp', '; '", "NO_BACKSLASH_ESCAPES", false)]
        [InlineData("select 1 as \"x\", '; '", "ANSI_QUOTES", false)]
        [InlineData("select 'it\\'s; '", Mode, false)]
        public void A_text_whose_strings_end_elsewhere_in_the_sessions_mode_is_a_comment(string body, string mode, bool isComment)
        {
            Assert.Equal(isComment, Build(Procedure(body, mode), isMariaDb: true).StartsWith(AsComment));
        }

        // The servers write the text of tables and views with backslash escapes also when their mode has none. There, \' ends the string
        // for the splitter, and the rest of the value would run.
        [Fact]
        public void A_string_in_a_view_cannot_become_a_statement()
        {
            var view = new MySqlDefinition(MySqlObjectKind.View, "v", "CREATE DEFINER=`app`@`%` VIEW `v` AS select 'a\\'; DROP TABLE t; -- ' AS `x`");

            var script = Build(view, mode: "NO_BACKSLASH_ESCAPES");

            Assert.StartsWith(AsComment, script);
            Assert.All(script.TrimEnd('\n').Split('\n'), line => Assert.StartsWith("-- ", line));
            Assert.Empty(MySqlScriptSplitter.Split(script, MySqlScriptRules.From("NO_BACKSLASH_ESCAPES", false)));
        }

        // Made on an ordinary server, run on one with NO_BACKSLASH_ESCAPES: cut at the semicolon, the DROP would run there.
        [Fact]
        public void A_script_with_an_escaped_quote_is_safe_on_another_server()
        {
            var text = "CREATE DEFINER=`app`@`%` VIEW `v` AS select 'a\\'; DROP TABLE t; -- ' AS `x`";

            var script = Build(new MySqlDefinition(MySqlObjectKind.View, "v", text));

            text = text.Replace("CREATE", "CREATE OR REPLACE");
            Assert.Equal($"SET @old_sql_mode = @@sql_mode, sql_mode = '{Mode}';\nDELIMITER $$\n{text}\n$$\nDELIMITER ;\nSET sql_mode = @old_sql_mode;\n", script);
            Assert.Equal(text, MySqlScriptSplitter.Split(script, MySqlScriptRules.From("NO_BACKSLASH_ESCAPES", false))[1].Text);
        }

        [Theory]
        [InlineData("CREATE TABLE `t` (\n  `a` int COMMENT 'x\\\\y'\n)", true)]
        [InlineData("CREATE TABLE `t` (\n  `a` int COMMENT 'xy'\n)", false)]
        public void A_table_with_a_backslash_needs_a_mode_with_escapes(string text, bool needed)
        {
            var script = Build(Table(text), mode: "ANSI_QUOTES,NO_BACKSLASH_ESCAPES");

            Assert.Equal(needed ? $"SET @old_sql_mode = @@sql_mode, sql_mode = 'ANSI_QUOTES';\n{text};\nSET sql_mode = @old_sql_mode;\n" : $"{text};\n", script);
        }

        [Fact]
        public void A_mode_cannot_end_its_string()
        {
            Assert.StartsWith("SET @old_sql_mode = @@sql_mode, sql_mode = 'ANSIDROPTABLEt';\n", Build(Procedure("select 1", "ANSI'; DROP TABLE t; "), isMariaDb: true));
        }

        [Fact]
        public void Line_breaks_of_a_body_stay_as_they_are()
        {
            Assert.Contains("\nbegin\r\nselect 1;\rselect 2;\r\nend\n$$\n", Build(Procedure("begin\r\nselect 1;\rselect 2;\r\nend\r\n")));
        }

        [Fact]
        public void An_executable_comment_in_a_body_is_read_as_the_server_reads_it()
        {
            Assert.DoesNotContain("Shown as a comment", Build(Procedure("begin /*! select 1; */ select 2; end")));
        }

        [Theory]
        [InlineData("Table", false, "-- The definition of the table `x y` is not shown: this user needs a privilege on the whole table, for example SELECT.\n")]
        [InlineData("View", true, "-- The definition of the view `x y` is not shown: this user needs the SHOW VIEW and SELECT privileges on it.\n")]
        [InlineData("Procedure", false, "-- The definition of the procedure `x y` is not shown: this user isn't its owner (DEFINER) and needs the SHOW_ROUTINE privilege.\n")]
        [InlineData("Function", true, "-- The definition of the function `x y` is not shown: this user isn't its owner (DEFINER) and needs the SHOW CREATE ROUTINE privilege.\n")]
        public void What_the_server_does_not_show_is_said(string kind, bool isMariaDb, string expected)
        {
            Assert.Equal(expected, Build(new MySqlDefinition(Enum.Parse<MySqlObjectKind>(kind), "x\ny", null), isMariaDb));
        }

        [Fact]
        public void A_view_of_the_server_itself_has_no_text()
        {
            Assert.Equal("-- The definition of the view `TABLES` is not shown: it is one of the server's own and has none.\n",
                Build(new MySqlDefinition(MySqlObjectKind.View, "TABLES", null, IsServersOwn: true)));
        }

        [Fact]
        public void A_procedure_and_a_function_of_one_name_are_both_there()
        {
            var script = MySqlDefinitionScript.Build(
                [
                    Procedure("select 1"),
                    new MySqlDefinition(MySqlObjectKind.Function, "p", "CREATE DEFINER=`app`@`%` FUNCTION `p`() RETURNS int\n    DETERMINISTIC\nreturn 1", Mode)
                ], new MySqlSession("app@%", Mode, IsMariaDb: true));

            Assert.Equal("-- `p` is a procedure and a function: both are here.\n"
                + SetMode + "DELIMITER $$\nCREATE OR REPLACE DEFINER=`app`@`%` PROCEDURE `p`()\nselect 1\n$$\nDELIMITER ;\n" + RestoreMode + "\n"
                + SetMode + "DELIMITER $$\nCREATE OR REPLACE DEFINER=`app`@`%` FUNCTION `p`() RETURNS int\n    DETERMINISTIC\nreturn 1\n$$\nDELIMITER ;\n" + RestoreMode, script);
        }

        // Whatever the text: the app runs it as the one statement it is, or nothing of it.
        [Fact]
        public void Nothing_but_the_servers_own_statement_ever_runs()
        {
            string[] parts = ["'", "\"", "`", "\\", "$$", "$1$", ";", "\n", "\r", " ", "-- ", "#", "/*", "*/", "/*!", "/*M!", "DELIMITER ;", "DELIMITER $$", "select 1", "é", "\u2028"];
            string[] modes = ["", "ANSI_QUOTES", "NO_BACKSLASH_ESCAPES", "ANSI_QUOTES,NO_BACKSLASH_ESCAPES"];
            var random = new Random(20261220);
            var ran = 0;
            for (var i = 0; i < 20_000; i++)
            {
                var body = string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => parts[random.Next(parts.Length)]));
                var isMariaDb = random.Next(2) == 0;
                var session = modes[random.Next(modes.Length)];
                var definition = random.Next(2) == 0
                    ? Procedure(body, modes[random.Next(modes.Length)])
                    : new MySqlDefinition(MySqlObjectKind.View, "v", "CREATE VIEW `v` AS " + body);

                // As the editor sends it.
                var script = Build(definition, isMariaDb, session).Replace("\r\n", "\n").Replace('\r', '\n');
                var statements = MySqlScriptSplitter.Split(script, MySqlScriptRules.From(session, isMariaDb)).Where(s => s.LeadingWords[0] != "SET").ToList();

                if (statements.Count == 0)
                {
                    continue;
                }
                ran++;
                var text = definition.Text!.Replace("\r\n", "\n").Replace('\r', '\n').Trim(' ', '\n')["CREATE".Length..];
                Assert.EndsWith(text, Assert.Single(statements).Text);

                // On a server with another mode the text is never cut either: what comes first, after the SET, has all of it.
                foreach (var other in modes)
                {
                    var first = MySqlScriptSplitter.Split(script, MySqlScriptRules.From(other, isMariaDb)).First(s => s.LeadingWords[0] != "SET");
                    Assert.Contains(text, first.Text);
                }
            }
            Assert.InRange(ran, 3_000, 19_000);
        }
    }
}
