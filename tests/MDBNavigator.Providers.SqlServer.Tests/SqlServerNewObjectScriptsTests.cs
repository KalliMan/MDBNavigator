using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    public class SqlServerNewObjectScriptsTests
    {
        private static SqlServerNewObjectScripts For(ObjectKind kind, string? existing = null) => new(kind, "[dbo].[new]", existing);

        [Fact]
        public void The_name_is_written_in_and_or_alter_is_taken_out()
        {
            var created = For(ObjectKind.Procedure).Read("-- a\ncreate or alter proc [old].[p] @a int as begin select 1; end;\nGO\n");

            Assert.Equal(ObjectKind.Procedure, created.Kind);
            Assert.Equal("-- a\nCREATE PROCEDURE [dbo].[new] @a int as begin select 1; end", created.Statement);
        }

        [Theory]
        [InlineData(ObjectKind.View, "")]
        [InlineData(ObjectKind.View, "ALTER VIEW v AS SELECT 1")]
        [InlineData(ObjectKind.View, "CREATE OR REPLACE VIEW v AS SELECT 1")]
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT 1\nGO\nDROP TABLE t")]
        [InlineData(ObjectKind.View, "CREATE VIEW v AS SELECT 1\nGO 2")]
        [InlineData(ObjectKind.View, "CREATE PROCEDURE p AS SELECT 1")]
        [InlineData(ObjectKind.Procedure, "CREATE TRIGGER t ON x AFTER INSERT AS SELECT 1")]
        [InlineData(ObjectKind.Procedure, "SET NOCOUNT ON")]
        public void Anything_but_one_create_of_an_allowed_kind_is_refused(ObjectKind kind, string text)
            => Assert.Throws<InvalidScriptException>(() => For(kind).Read(text));

        [Fact]
        public void Comments_stand_in_a_batch_of_their_own()
        {
            var scripts = For(ObjectKind.View);

            var script = scripts.ForEditor(scripts.Read("CREATE VIEW v AS SELECT 1"), false, ["one", "two"]);

            Assert.Equal("-- one\n-- two\nGO\nCREATE VIEW [dbo].[new] AS SELECT 1\nGO\n", script);
        }

        [Theory]
        [InlineData(ObjectKind.View, "V", "CREATE VIEW v AS SELECT 1")]
        [InlineData(ObjectKind.Procedure, "P", "CREATE PROCEDURE p AS SELECT 1")]
        [InlineData(ObjectKind.Function, "FN", "CREATE FUNCTION f(@a int = 1) RETURNS int AS BEGIN RETURN @a END")]
        [InlineData(ObjectKind.Function, "IF", "CREATE FUNCTION f() RETURNS TABLE AS RETURN (SELECT 1 AS x)")]
        [InlineData(ObjectKind.Function, "TF", "CREATE FUNCTION f() RETURNS @t TABLE (x int) AS BEGIN RETURN END")]
        public void Replacing_one_of_the_same_type_alters_it(ObjectKind kind, string existing, string text)
        {
            var scripts = For(kind, existing);

            var script = scripts.ForEditor(scripts.Read(text), true, []);

            Assert.StartsWith("CREATE OR ALTER ", script);
            Assert.DoesNotContain("DROP", script);
        }

        [Theory]
        [InlineData(ObjectKind.Function, "P", "CREATE FUNCTION f() RETURNS int AS BEGIN RETURN 1 END", "DROP PROCEDURE [dbo].[new];")]
        [InlineData(ObjectKind.Procedure, "IF", "CREATE PROCEDURE p AS SELECT 1", "DROP FUNCTION [dbo].[new];")]
        [InlineData(ObjectKind.Function, "FN", "CREATE FUNCTION f() RETURNS TABLE AS RETURN (SELECT 1 AS x)", "DROP FUNCTION [dbo].[new];")]
        [InlineData(ObjectKind.Function, "IF", "CREATE FUNCTION f() RETURNS @t TABLE (x int) AS BEGIN RETURN END", "DROP FUNCTION [dbo].[new];")]
        [InlineData(ObjectKind.Function, "TF", "CREATE FUNCTION f() RETURNS TABLE AS RETURN (SELECT 1 AS x)", "DROP FUNCTION [dbo].[new];")]
        [InlineData(ObjectKind.Function, "IF", "CREATE FUNCTION f() RETURNS int AS BEGIN RETURN 1 END", "DROP FUNCTION [dbo].[new];")]
        public void Replacing_one_of_another_type_drops_it_in_a_transaction(ObjectKind kind, string existing, string text, string drop)
        {
            var scripts = For(kind, existing);
            var created = scripts.Read(text);

            var script = scripts.ForEditor(created, true, []);

            Assert.Equal($"BEGIN TRANSACTION;\nGO\n{drop}\nGO\n{created.Statement}\nGO\nCOMMIT;\nGO\n", script);
        }

        [Theory]
        [InlineData("CREATE FUNCTION f(@returns int, @b nvarchar(20) = 'RETURNS TABLE') RETURNS [int] AS BEGIN RETURN 1 END", "FN")]
        [InlineData("CREATE FUNCTION f() /* RETURNS TABLE */ RETURNS decimal(10, 2) AS BEGIN RETURN 1 END", "FN")]
        [InlineData("CREATE FUNCTION f() RETURNS\n-- x\nTABLE AS RETURN (SELECT 1 AS x)", "IF")]
        [InlineData("CREATE FUNCTION f() RETURNS @result TABLE (x int) AS BEGIN RETURN END", "TF")]
        [InlineData("CREATE FUNCTION f() AS BEGIN RETURN 1 END", null)]
        public void What_a_function_returns_is_read_from_its_text(string text, string? type)
            => Assert.Equal(type, SqlServerNewObjectScripts.FunctionType(text));

        [Theory]
        [InlineData(ObjectKind.View, "V", false, null)]
        [InlineData(ObjectKind.View, "V", true, "It has indexes, which replacing it would drop.")]
        [InlineData(ObjectKind.Function, "P", false, null)]
        [InlineData(ObjectKind.Function, "FS", false, "It is a CLR module, which is not replaced.")]
        [InlineData(ObjectKind.View, "U", false, "It is a table, which is not replaced with a view.")]
        [InlineData(ObjectKind.Procedure, "V", false, "It is a view, which is not replaced with a procedure or function.")]
        public void What_can_be_replaced(ObjectKind kind, string type, bool hasIndexes, string? why)
            => Assert.Equal(why, SqlServerObjectConverter.Existing(kind, type, hasIndexes).WhyNotReplace);

        [Theory]
        [InlineData(null, false, "CREATE FUNCTION [dbo].[new]", false)]
        [InlineData("FN", true, "CREATE OR ALTER FUNCTION [dbo].[new]", false)]
        [InlineData("IF", true, "BEGIN TRANSACTION;\nGO\nDROP FUNCTION [dbo].[new];\nGO\nCREATE FUNCTION [dbo].[new]", true)]
        [InlineData("P", true, "BEGIN TRANSACTION;\nGO\nDROP PROCEDURE [dbo].[new];\nGO\nCREATE FUNCTION [dbo].[new]", true)]
        public void Creating_runs_one_script_and_says_what_a_drop_loses(string? existing, bool replace, string start, bool losesPermissions)
        {
            var scripts = For(ObjectKind.Function, existing);

            var steps = scripts.ForCreate(scripts.Read("CREATE FUNCTION f() RETURNS int AS BEGIN RETURN 1 END"), replace);

            Assert.StartsWith(start, Assert.Single(steps.Scripts));
            Assert.Equal(losesPermissions ? CreateSteps.PermissionsGone : null, steps.Note);
            Assert.Null(steps.OldGoneAfter);
        }
    }
}
