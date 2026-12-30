using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.PostgreSQL.Tests
{
    public class PostgresNewObjectScriptsTests
    {
        private static PostgresNewObjectScripts For(ObjectKind kind, string? drop = null) => new(kind, "\"public\".\"new\"", drop);

        [Fact]
        public void The_name_from_the_form_is_written_into_the_one_statement()
        {
            var created = For(ObjectKind.Function).Read("CREATE OR REPLACE FUNCTION old(a int) RETURNS int LANGUAGE sql AS $$ SELECT 1; SELECT a $$;\n-- after");

            Assert.Equal(ObjectKind.Function, created.Kind);
            Assert.Equal("CREATE FUNCTION \"public\".\"new\"(a int) RETURNS int LANGUAGE sql AS $$ SELECT 1; SELECT a $$", created.Statement);
        }

        [Fact]
        public void A_procedure_may_become_a_function_and_the_other_way_round()
        {
            Assert.Equal(ObjectKind.Function, For(ObjectKind.Procedure).Read("CREATE FUNCTION f() RETURNS void LANGUAGE sql AS ''").Kind);
            Assert.Equal(ObjectKind.Procedure, For(ObjectKind.Function).Read("CREATE PROCEDURE p() LANGUAGE sql AS ''").Kind);
        }

        [Theory]
        [InlineData(ObjectKind.View, "")]
        [InlineData(ObjectKind.View, "DROP VIEW v")]
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT 1; DROP TABLE t")]
        [InlineData(ObjectKind.View, "CREATE FUNCTION f() RETURNS int LANGUAGE sql AS 'select 1'")]
        [InlineData(ObjectKind.Procedure, "CREATE VIEW v AS SELECT 1")]
        public void Anything_but_one_create_of_an_allowed_kind_is_refused(ObjectKind kind, string text)
        {
            var refused = Assert.Throws<InvalidScriptException>(() => For(kind).Read(text));

            Assert.Contains(kind == ObjectKind.View ? "for a view" : "for a procedure or function", refused.Message);
        }

        [Fact]
        public void For_the_editor_it_has_the_comments_and_a_semicolon()
        {
            var scripts = For(ObjectKind.View, "DROP VIEW \"public\".\"new\"");
            var created = scripts.Read("CREATE VIEW v AS SELECT 1");

            Assert.Equal("-- one\n-- two\nCREATE VIEW \"public\".\"new\" AS SELECT 1;", scripts.ForEditor(created, false, ["one", "two"]));
        }

        [Fact]
        public void Replacing_drops_and_creates_in_one_transaction()
        {
            var scripts = For(ObjectKind.View, "DROP VIEW \"public\".\"new\"");
            var created = scripts.Read("CREATE VIEW v AS SELECT 1 -- last");

            Assert.Equal("BEGIN;\nDROP VIEW \"public\".\"new\";\nCREATE VIEW \"public\".\"new\" AS SELECT 1 -- last\n;\nCOMMIT;",
                scripts.ForEditor(created, true, []));
        }

        [Fact]
        public void Creating_runs_one_script_and_says_what_a_drop_loses()
        {
            var scripts = For(ObjectKind.View, "DROP VIEW \"public\".\"new\"");
            var created = scripts.Read("CREATE VIEW v AS SELECT 1");

            var plain = scripts.ForCreate(created, false);
            var replacing = scripts.ForCreate(created, true);

            Assert.Equal(["CREATE VIEW \"public\".\"new\" AS SELECT 1;"], plain.Scripts);
            Assert.Null(plain.Note);
            Assert.Equal([scripts.ForEditor(created, true, [])], replacing.Scripts);
            Assert.StartsWith("BEGIN;\nDROP VIEW", replacing.Scripts[0]);
            Assert.Equal(CreateSteps.PermissionsGone, replacing.Note);
            Assert.Null(replacing.OldGoneAfter);
        }
    }
}
