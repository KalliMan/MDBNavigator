using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public class SqliteNewObjectScriptsTests
    {
        private static SqliteNewObjectScripts Scripts(bool hasOldView = false, ObjectKind kind = ObjectKind.View) => new(kind, "\"new\"", hasOldView);

        [Fact]
        public void The_name_is_written_in()
        {
            var created = Scripts().Read("CREATE VIEW [old v] AS SELECT ';' AS x;");

            Assert.Equal("CREATE VIEW \"new\" AS SELECT ';' AS x", created.Statement);
        }

        [Theory]
        [InlineData("")]
        [InlineData("CREATE VIEW v AS SELECT 1; DROP TABLE t")]
        [InlineData("CREATE TRIGGER t AFTER INSERT ON x BEGIN SELECT 1; END")]
        [InlineData("CREATE TEMP VIEW v AS SELECT 1")]
        [InlineData("DROP VIEW v")]
        public void Anything_but_one_create_view_is_refused(string text) => Assert.Throws<InvalidScriptException>(() => Scripts().Read(text));

        [Fact]
        public void A_routine_is_never_read()
            => Assert.Throws<InvalidScriptException>(() => Scripts(kind: ObjectKind.Procedure).Read("CREATE VIEW v AS SELECT 1"));

        [Fact]
        public void For_the_editor_it_has_comments_and_replacing_drops_in_a_transaction()
        {
            var scripts = Scripts(hasOldView: true);
            var created = scripts.Read("CREATE VIEW v AS SELECT 1");

            Assert.Equal("-- one\nCREATE VIEW \"new\" AS SELECT 1;", scripts.ForEditor(created, false, ["one"]));
            Assert.Equal("BEGIN;\nDROP VIEW \"new\";\nCREATE VIEW \"new\" AS SELECT 1;\nCOMMIT;", scripts.ForEditor(created, true, []));
        }

        [Fact]
        public void Creating_runs_one_script()
        {
            var scripts = Scripts(hasOldView: true);
            var created = scripts.Read("CREATE VIEW v AS SELECT 1");

            Assert.Equal(["CREATE VIEW \"new\" AS SELECT 1;"], scripts.ForCreate(created, false).Scripts);
            var replacing = scripts.ForCreate(created, true);
            Assert.Equal(["BEGIN;\nDROP VIEW \"new\";\nCREATE VIEW \"new\" AS SELECT 1;\nCOMMIT;"], replacing.Scripts);
            Assert.Null(replacing.OldGoneAfter);
            Assert.Null(replacing.Note);
        }
    }
}
