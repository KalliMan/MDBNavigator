using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // What Convert to… runs and shows. That it works is in OracleObjectConversionTests, against the servers.
    public class OracleNewObjectScriptsTests
    {
        private const string Function = "CREATE FUNCTION f RETURN NUMBER IS BEGIN RETURN 1; END;";

        private static OracleNewObjectScripts New(ObjectKind kind, OracleOldObject? old = null) => new(kind, "SHOP", "Made", old);

        [Theory]
        [InlineData(ObjectKind.View, "CREATE VIEW x.v AS SELECT 1 AS a FROM dual;", "CREATE VIEW \"Made\" AS SELECT 1 AS a FROM dual")]
        [InlineData(ObjectKind.Function, Function + "\n/\n", "CREATE FUNCTION \"Made\" RETURN NUMBER IS BEGIN RETURN 1; END;")]
        // PL/SQL needs the last one.
        [InlineData(ObjectKind.Procedure, "CREATE PROCEDURE p IS BEGIN NULL; END", "CREATE PROCEDURE \"Made\" IS BEGIN NULL; END\n;")]
        [InlineData(ObjectKind.Procedure, "CREATE PROCEDURE p IS BEGIN NULL; END -- the end", "CREATE PROCEDURE \"Made\" IS BEGIN NULL; END -- the end\n;")]
        public void The_statement_gets_the_name(ObjectKind kind, string text, string statement) => Assert.Equal(statement, New(kind).Read(text).Statement);

        [Theory]
        [InlineData(ObjectKind.View, "")]
        [InlineData(ObjectKind.View, "DROP TABLE t")]
        [InlineData(ObjectKind.View, Function)]
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT 1 AS a FROM dual; DROP TABLE t")]
        [InlineData(ObjectKind.Function, Function + "\n/\nDROP TABLE t")]
        [InlineData(ObjectKind.Function, "CREATE VIEW v AS SELECT 1 AS a FROM dual")]
        // Nothing can end these in a script: the script would be a comment, and the view reported as created.
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT 1 AS a FROM dual WHERE dummy = 'X")]
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT 1 AS a FROM dual /* cut")]
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT 1 AS \"a")]
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT q'[abc AS a FROM dual")]
        [InlineData(ObjectKind.Function, "CREATE FUNCTION f RETURN NUMBER IS BEGIN RETURN 'x; END;")]
        [InlineData(ObjectKind.Function, "SET SERVEROUTPUT ON\n" + Function)]
        public void Anything_but_one_create_is_refused(ObjectKind kind, string text)
            => Assert.Equal(NewObject.NotOneCreate(kind).Message, Assert.Throws<InvalidScriptException>(() => New(kind).Read(text)).Message);

        private const string Macro = "WITH FUNCTION m RETURN VARCHAR2 sql_macro IS BEGIN RETURN 'SELECT 1 AS x FROM dual'; END; SELECT x FROM m()";

        // Oracle would run the macro while it creates the view.
        [Theory]
        [InlineData("CREATE VIEW v AS " + Macro)]
        [InlineData("CREATE VIEW v AS SELECT x FROM (" + Macro + ")")]
        public void A_view_that_declares_a_SQL_macro_is_refused(string text)
            => Assert.StartsWith("In the AI's answer the view declares a SQL macro", Assert.Throws<InvalidScriptException>(() => New(ObjectKind.View).Read(text)).Message);

        // Only the word of Oracle counts: not one in a text, a comment or quotes.
        [Fact]
        public void The_macros_word_elsewhere_is_no_macro()
            => Assert.NotNull(New(ObjectKind.View).Read("CREATE VIEW v AS SELECT 'SQL_MACRO' AS \"SQL_MACRO\" /* SQL_MACRO */ FROM dual -- SQL_MACRO"));

        // Under the new name it would call whatever has the old one there.
        [Theory]
        [InlineData("RETURN n * shop.f(n - 1)", false)]
        [InlineData("RETURN n * other.f(n - 1)", true)]
        [InlineData("IF n = 2 THEN RETURN f; END IF; RETURN n * f(n - 1)", false)]
        [InlineData("SELECT SUM(f.a) INTO n FROM t f; RETURN n", false)]
        [InlineData("RETURN n * f(n - 1)", true)]
        public void A_name_that_cant_be_changed_everywhere_is_refused(string body, bool isRead)
        {
            string Text(string name) => $"CREATE FUNCTION {name}(n NUMBER) RETURN NUMBER IS BEGIN {body}; END {name};";

            if (isRead)
            {
                Assert.EndsWith("END \"Made\";", New(ObjectKind.Function).Read(Text("f")).Statement);
            }
            else
            {
                Assert.StartsWith("In the AI's answer the function is named F, and this name also stands where", Assert.Throws<InvalidScriptException>(() => New(ObjectKind.Function).Read(Text("f"))).Message);
            }
            // With the right name there is nothing to change.
            Assert.EndsWith("END f;", new OracleNewObjectScripts(ObjectKind.Function, "SHOP", "F", null).Read(Text("f")).Statement);
        }

        [Fact]
        public void A_new_object_is_one_script()
        {
            var scripts = New(ObjectKind.Function);
            var steps = scripts.ForCreate(scripts.Read(Function), replace: false);

            Assert.Equal("\"Made\"", scripts.QualifiedName);
            Assert.Equal("CREATE FUNCTION \"Made\" RETURN NUMBER IS BEGIN RETURN 1; END;\n/", Assert.Single(steps.Scripts).ReplaceLineEndings("\n").Trim());
            Assert.Null(steps.OldGoneAfter);
            Assert.Null(steps.Note);
        }

        [Theory]
        [InlineData(false, "CREATE OR REPLACE FUNCTION \"Made\" RETURN")]
        [InlineData(true, "CREATE OR REPLACE NONEDITIONABLE FUNCTION \"Made\" RETURN")]
        public void The_same_kind_is_replaced_in_place(bool isNonEditionable, string start)
        {
            var scripts = New(ObjectKind.Function, new OracleOldObject("FUNCTION", isNonEditionable, "old"));
            var created = scripts.Read(Function);
            var steps = scripts.ForCreate(created, replace: true);

            Assert.StartsWith(start, Assert.Single(steps.Scripts));
            Assert.Null(steps.OldGoneAfter);
            Assert.Contains(start, scripts.ForEditor(created, replace: true, ["A note"]));
            Assert.DoesNotContain("REPLACE", scripts.ForEditor(created, replace: false, []));
        }

        // Also in the text that is compiled first: the word decides what it can use. Not in one of the other kind, which comes in the old one's place.
        [Theory]
        [InlineData("FUNCTION", true, "CREATE NONEDITIONABLE FUNCTION \"Made\" RETURN")]
        [InlineData("FUNCTION", false, "CREATE FUNCTION \"Made\" RETURN")]
        [InlineData("PROCEDURE", true, "CREATE FUNCTION \"Made\" RETURN")]
        public void The_text_has_the_old_ones_word(string kind, bool isNonEditionable, string start)
            => Assert.StartsWith(start, New(ObjectKind.Function, new OracleOldObject(kind, isNonEditionable, "old")).Read("CREATE EDITIONABLE" + Function["CREATE".Length..]).Statement);

        [Fact]
        public void A_view_loses_its_comments()
        {
            var scripts = New(ObjectKind.View, new OracleOldObject("VIEW", false, null, HasComments: true));

            Assert.Equal("Comments on the old view are gone.", scripts.ForCreate(scripts.Read("CREATE VIEW v AS SELECT 1 AS a FROM dual"), replace: true).Note);
        }

        [Fact]
        public void The_other_kind_is_dropped_first()
        {
            var scripts = New(ObjectKind.Procedure, new OracleOldObject("PROCEDURE", false, "the old one"));
            var created = scripts.Read(Function);
            var steps = scripts.ForCreate(created, replace: true);

            Assert.Equal(2, steps.Scripts.Count);
            Assert.StartsWith("DROP PROCEDURE \"Made\"", steps.Scripts[0]);
            Assert.StartsWith("CREATE FUNCTION", steps.Scripts[1]);
            Assert.Equal((1, "the old one", CreateSteps.PermissionsGone), (steps.OldGoneAfter, steps.OldDefinition, steps.Note));
            var shown = scripts.ForEditor(created, replace: true, []);
            Assert.True(shown.IndexOf("DROP PROCEDURE", StringComparison.Ordinal) < shown.IndexOf("CREATE FUNCTION", StringComparison.Ordinal));
            Assert.Equal(2, OracleScriptSplitter.Split(shown).Statements.Count);
        }
    }
}
