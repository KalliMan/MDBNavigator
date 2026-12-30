using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    public class MongoNewObjectScriptsTests
    {
        private static MongoNewObjectScripts Scripts(ObjectKind kind = ObjectKind.View) => new(kind, "new view");

        [Fact]
        public void The_command_is_written_again_with_the_name_of_the_form()
        {
            var created = Scripts().Read("// a\ndb.createView(\"old\", \"films\", [{ $match: { year: NumberInt(2006) } }]);");

            Assert.Equal(ObjectKind.View, created.Kind);
            Assert.StartsWith("db.createView(\"new view\", \"films\", [", created.Statement);
            Assert.Contains("$match", created.Statement);
            Assert.DoesNotContain("// a", created.Statement);
        }

        [Theory]
        [InlineData("")]
        [InlineData("db.films.find({})")]
        [InlineData("db.createView(\"v\", \"films\", []); db.films.drop()")]
        [InlineData("db.createView(\"v\", \"films\", [])\ndb.films.drop()")]
        [InlineData("db.createView(\"v\", \"films\", [{ $where: \"1\" }]); while(true){}")]
        [InlineData("CREATE VIEW v AS SELECT 1")]
        public void Anything_but_one_create_view_is_refused(string text) => Assert.Throws<InvalidScriptException>(() => Scripts().Read(text));

        [Fact]
        public void A_routine_is_never_read()
            => Assert.Throws<InvalidScriptException>(() => Scripts(ObjectKind.Function).Read("db.createView(\"v\", \"films\", [])"));

        [Fact]
        public void For_the_editor_the_comments_are_javascript_comments()
        {
            var scripts = Scripts();
            var created = scripts.Read("db.createView(\"v\", \"films\", [])");

            Assert.Equal("// one\n// two\n" + created.Statement, scripts.ForEditor(created, false, ["one", "two"]));
            Assert.Equal(created.Statement, scripts.ForEditor(created, true, []));
        }

        [Fact]
        public void Creating_runs_the_one_command()
        {
            var scripts = Scripts();
            var created = scripts.Read("db.createView(\"v\", \"films\", [])");

            var steps = scripts.ForCreate(created, false);

            Assert.Equal([created.Statement], steps.Scripts);
            Assert.Null(steps.OldGoneAfter);
        }
    }
}
