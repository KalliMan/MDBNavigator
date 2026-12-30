using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.MySql.Tests
{
    public class MySqlNewObjectScriptsTests
    {
        private static MySqlNewObjectScripts For(ObjectKind kind, MySqlObjectKind? existing = null, bool isMariaDb = false)
            => new(kind, "`new`", MySqlScriptRules.From("", isMariaDb), existing);

        [Fact]
        public void The_name_is_written_in_and_or_replace_is_taken_out()
        {
            var created = For(ObjectKind.View).Read("-- a\nCREATE OR REPLACE VIEW `old`.`v` AS SELECT ';';\n");

            Assert.Equal("-- a\nCREATE VIEW `new` AS SELECT ';'", created.Statement);
        }

        [Theory]
        [InlineData(ObjectKind.View, "")]
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT 1; DROP TABLE t")]
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT 1 /*! ; DROP TABLE t */")]
        [InlineData(ObjectKind.View, "DELIMITER $$\nCREATE VIEW v AS SELECT 1; DROP TABLE t$$")]
        [InlineData(ObjectKind.View, "CREATE DEFINER=`a`@`%` VIEW v AS SELECT 1")]
        [InlineData(ObjectKind.View, "CREATE PROCEDURE p() SELECT 1")]
        [InlineData(ObjectKind.Procedure, "CREATE PROCEDURE p() SELECT 1; DROP TABLE t")]
        [InlineData(ObjectKind.Procedure, "  delimiter //\nCREATE PROCEDURE p() SELECT 1; DROP TABLE t//")]
        [InlineData(ObjectKind.Procedure, "CREATE PROCEDURE p() SELECT 1 /*! ; DROP TABLE t */")]
        [InlineData(ObjectKind.Procedure, "DELIMITER $$\nCREATE PROCEDURE p() BEGIN END$$\nDROP TABLE t$$")]
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT CASE WHEN 1 THEN 2 END; DROP TABLE t")]
        [InlineData(ObjectKind.View, "DELIMITER $$\nCREATE VIEW v AS SELECT IF(1, 2, 3); DROP TABLE t$$\nDELIMITER ;")]
        public void Anything_but_one_create_of_an_allowed_kind_is_refused(ObjectKind kind, string text)
            => Assert.Throws<InvalidScriptException>(() => For(kind).Read(text));

        [Theory]
        [InlineData(ObjectKind.Procedure,
            "CREATE PROCEDURE p() BEGIN IF 1 THEN WHILE 0 DO SELECT ';'; END WHILE; END IF; SELECT 2; END;\n",
            "CREATE PROCEDURE `new`() BEGIN IF 1 THEN WHILE 0 DO SELECT ';'; END WHILE; END IF; SELECT 2; END")]
        [InlineData(ObjectKind.Function,
            "  CREATE FUNCTION f(a int) RETURNS int\nbegin\n  IF a > 0 THEN\n    SET a = a - 1;\n  END IF;\n  RETURN a;\nend ; ;\n",
            "CREATE FUNCTION `new`(a int) RETURNS int\nbegin\n  IF a > 0 THEN\n    SET a = a - 1;\n  END IF;\n  RETURN a;\nend")]
        [InlineData(ObjectKind.Procedure,
            "-- a; b\nCREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END",
            "-- a; b\nCREATE PROCEDURE `new`() BEGIN SELECT 1; SELECT 2; END")]
        [InlineData(ObjectKind.Procedure,
            "DELIMITER $$\nCREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END;$$\nDELIMITER ;\n",
            "CREATE PROCEDURE `new`() BEGIN SELECT 1; SELECT 2; END")]
        [InlineData(ObjectKind.Procedure,
            "CREATE PROCEDURE p(a int) IF a > 0 THEN SELECT 1; ELSE SELECT 2; END IF",
            "CREATE PROCEDURE `new`(a int) IF a > 0 THEN SELECT 1; ELSE SELECT 2; END IF")]
        public void A_compound_body_is_taken_whole_and_runs_in_a_tab(ObjectKind kind, string text, string statement)
        {
            var scripts = For(kind);

            var created = scripts.Read(text);
            var script = scripts.ForEditor(created, false, ["one"]);

            Assert.Equal(statement, created.Statement);
            Assert.Equal($"-- one\nDELIMITER $$\n{statement}\n$$\nDELIMITER ;\n", script);
            Assert.Equal(statement, Assert.Single(MySqlScriptSplitter.Split(script, MySqlScriptRules.From("", false))).Text);
        }

        [Fact]
        public void A_routine_stands_between_delimiter_lines_and_a_view_ends_with_a_semicolon()
        {
            var routine = For(ObjectKind.Function);
            var view = For(ObjectKind.View);

            Assert.Equal("-- one\nDELIMITER $$\nCREATE FUNCTION `new`() RETURNS int RETURN 1\n$$\nDELIMITER ;\n",
                routine.ForEditor(routine.Read("CREATE FUNCTION f() RETURNS int RETURN 1"), false, ["one"]));
            Assert.Equal("CREATE VIEW `new` AS SELECT 1 -- x\n;", view.ForEditor(view.Read("CREATE VIEW v AS SELECT 1 -- x"), false, []));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_view_is_replaced_in_one_statement(bool isMariaDb)
        {
            var scripts = For(ObjectKind.View, MySqlObjectKind.View, isMariaDb);

            Assert.Equal("CREATE OR REPLACE VIEW `new` AS SELECT 1;", scripts.ForEditor(scripts.Read("CREATE VIEW v AS SELECT 1"), true, []));
        }

        [Fact]
        public void MariaDb_replaces_a_routine_of_the_same_kind_and_drops_one_of_the_other()
        {
            var same = For(ObjectKind.Procedure, MySqlObjectKind.Procedure, isMariaDb: true);
            var other = For(ObjectKind.Procedure, MySqlObjectKind.Function, isMariaDb: true);

            Assert.StartsWith("DELIMITER $$\nCREATE OR REPLACE PROCEDURE `new`", same.ForEditor(same.Read("CREATE PROCEDURE p() SELECT 1"), true, []));
            Assert.StartsWith("DROP FUNCTION `new`;\nDELIMITER $$\nCREATE PROCEDURE `new`", other.ForEditor(other.Read("CREATE PROCEDURE p() SELECT 1"), true, []));
        }

        [Fact]
        public void MySql_drops_a_routine_in_front()
        {
            var scripts = For(ObjectKind.Procedure, MySqlObjectKind.Procedure);

            Assert.StartsWith("DROP PROCEDURE `new`;\nDELIMITER $$\nCREATE PROCEDURE `new`", scripts.ForEditor(scripts.Read("CREATE PROCEDURE p() SELECT 1"), true, []));
        }

        [Fact]
        public void Creating_a_new_object_runs_its_statement()
        {
            var view = For(ObjectKind.View);
            var routine = For(ObjectKind.Procedure);

            Assert.Equal(["CREATE VIEW `new` AS SELECT 1;"], view.ForCreate(view.Read("CREATE VIEW v AS SELECT 1"), false).Scripts);
            Assert.Equal(["DELIMITER $$\nCREATE PROCEDURE `new`() SELECT 1\n$$\nDELIMITER ;\n"], routine.ForCreate(routine.Read("CREATE PROCEDURE p() SELECT 1"), false).Scripts);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Replacing_a_view_takes_one_statement_and_loses_nothing(bool isMariaDb)
        {
            var scripts = For(ObjectKind.View, MySqlObjectKind.View, isMariaDb);

            var steps = scripts.ForCreate(scripts.Read("CREATE VIEW v AS SELECT 1"), true);

            Assert.Contains("CREATE OR REPLACE ", Assert.Single(steps.Scripts));
            Assert.Null(steps.Note);
            Assert.Null(steps.OldGoneAfter);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_routine_of_the_other_kind_is_dropped_behind_the_new_one(bool isMariaDb)
        {
            var scripts = For(ObjectKind.Procedure, MySqlObjectKind.Procedure, isMariaDb);

            var steps = scripts.ForCreate(scripts.Read("CREATE FUNCTION f() RETURNS int RETURN 1"), true);

            Assert.Equal(["DELIMITER $$\nCREATE FUNCTION `new`() RETURNS int RETURN 1\n$$\nDELIMITER ;\n", "DROP PROCEDURE `new`;"], steps.Scripts);
            Assert.Null(steps.OldGoneAfter);
            Assert.Equal(CreateSteps.PermissionsGone, steps.Note);
        }

        // CREATE OR REPLACE keeps the permissions, but drops the old routine even when it then fails.
        [Fact]
        public void MariaDb_tries_a_routine_under_another_name_before_it_replaces_the_old_one()
        {
            var scripts = new MySqlNewObjectScripts(ObjectKind.Procedure, "`new`", MySqlScriptRules.From("", true), MySqlObjectKind.Procedure, "the old one");

            var steps = scripts.ForCreate(scripts.Read("CREATE PROCEDURE p() SELECT 1"), true);

            Assert.Equal(3, steps.Scripts.Count);
            Assert.StartsWith("DELIMITER $$\nCREATE PROCEDURE `mdbnav_check_", steps.Scripts[0]);
            var checkName = steps.Scripts[0].Split('`')[1];
            Assert.Equal([$"DROP PROCEDURE `{checkName}`;", "DELIMITER $$\nCREATE OR REPLACE PROCEDURE `new`() SELECT 1\n$$\nDELIMITER ;\n"], steps.Scripts.Skip(1));
            Assert.Equal(2, steps.OldGoneAfter);
            Assert.Equal("the old one", steps.OldDefinition);
            Assert.Null(steps.Note);
        }

        [Fact]
        public void MySql_tries_a_routine_under_another_name_before_it_drops_the_old_one()
        {
            var scripts = new MySqlNewObjectScripts(ObjectKind.Function, "`new`", MySqlScriptRules.From("", false), MySqlObjectKind.Function, "the old one");

            var steps = scripts.ForCreate(scripts.Read("CREATE FUNCTION f() RETURNS int RETURN 1"), true);

            Assert.Equal(4, steps.Scripts.Count);
            Assert.Matches(@"^DELIMITER \$\$\nCREATE FUNCTION `mdbnav_check_[0-9a-f]{8}`\(\) RETURNS int RETURN 1\n\$\$\nDELIMITER ;\n$", steps.Scripts[0]);
            var checkName = steps.Scripts[0].Split('`')[1];
            Assert.Equal([$"DROP FUNCTION `{checkName}`;", "DROP FUNCTION `new`;", "DELIMITER $$\nCREATE FUNCTION `new`() RETURNS int RETURN 1\n$$\nDELIMITER ;\n"],
                steps.Scripts.Skip(1));
            Assert.Equal(2, steps.OldGoneAfter);
            Assert.Equal("the old one", steps.OldDefinition);
            Assert.Equal(CreateSteps.PermissionsGone, steps.Note);
        }
    }
}
