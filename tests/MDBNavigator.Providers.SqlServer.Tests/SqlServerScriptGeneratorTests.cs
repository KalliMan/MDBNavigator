using Microsoft.Data.SqlClient;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The scripts built without the catalog. The generator's connection is never opened: these methods don't use it.
    public class SqlServerScriptGeneratorTests
    {
        private static SqlServerScriptGenerator Generator() => new(new SqlConnection());

        // A name can't leave its brackets, nor, with a line break, the comment it stands in.
        [Theory]
        [InlineData("a\"b", "[a\"b]", "[a\"b]", "[a\"b_new]", "[a\"b_new]")]
        [InlineData("a]b", "[a]]b]", "[a]]b]", "[a]]b_new]", "[a]]b_new]")]
        [InlineData("a`b", "[a`b]", "[a`b]", "[a`b_new]", "[a`b_new]")]
        [InlineData("a\nDROP TABLE t", "[a\nDROP TABLE t]", "[a DROP TABLE t]", "[a\nDROP TABLE t_new]", "[a DROP TABLE t_new]")]
        public async Task The_database_scripts_keep_a_name_in_its_brackets_and_comments(string name, string quoted, string inComment, string renamed, string renamedInComment)
        {
            var drop = Generator().GetDropDatabaseScript(name);
            Assert.Contains($"\n-- ALTER DATABASE {inComment} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;\n", drop);
            Assert.EndsWith($"\nDROP DATABASE {quoted};", drop);

            var rename = await Generator().GetRenameDatabaseScript(name);
            Assert.EndsWith($"\n-- ALTER DATABASE {inComment} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;\nALTER DATABASE {quoted} MODIFY NAME = {renamed};"
                + $"\n-- ALTER DATABASE {renamedInComment} SET MULTI_USER;", rename);
        }

        [Fact]
        public async Task An_empty_database_name_is_refused()
        {
            Assert.Throws<ArgumentException>(() => Generator().GetDropDatabaseScript(""));
            await Assert.ThrowsAsync<ArgumentException>(() => Generator().GetRenameDatabaseScript(""));
        }

        [Fact]
        public void A_drop_script_quotes_schema_and_name()
        {
            Assert.Equal("DROP TABLE [dbo].[users];", Generator().GetDropTableScript("dbo", "users"));
            Assert.Equal("DROP TABLE [Sales Data].[Order]]Items];", Generator().GetDropTableScript("Sales Data", "Order]Items"));
            Assert.Equal("DROP VIEW [dbo].[Übersicht];", Generator().GetDropViewScript("dbo", "Übersicht"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("a\0b")]
        public void An_invalid_name_is_refused(string name)
        {
            Assert.Equal("schema", Assert.Throws<ArgumentException>(() => Generator().GetDropTableScript(name, "t")).ParamName);
            Assert.Equal("name", Assert.Throws<ArgumentException>(() => Generator().GetDropTableScript("dbo", name)).ParamName);
        }

        [Theory]
        [InlineData(null, "SELECT * FROM [dbo].[t]")]
        [InlineData(-1, "SELECT * FROM [dbo].[t]")]
        [InlineData(0, "SELECT TOP (0) * FROM [dbo].[t]")]
        [InlineData(100, "SELECT TOP (100) * FROM [dbo].[t]")]
        public void The_top_N_script_limits_only_for_zero_or_more(int? recordsNumber, string expected)
        {
            Assert.Equal(expected, Generator().GetTopNTableRecordsScript("dbo", "t", recordsNumber));
        }

        [Fact]
        public void The_new_table_script_has_an_identity_key()
        {
            Assert.Equal(
                "CREATE TABLE [my]]schema].[MyTable]\n(\n    [Id] int IDENTITY(1,1) NOT NULL,\n    CONSTRAINT [PK_MyTable] PRIMARY KEY ([Id])\n);",
                Generator().GetCreateNewTableScript("my]schema"));
        }

        // Each is one batch, closed by a GO.
        [Fact]
        public void The_module_templates_quote_the_schema_and_end_with_GO()
        {
            var generator = Generator();

            Assert.StartsWith("CREATE OR ALTER PROCEDURE [my]]schema].[MyProcName]\n    @Id int,\n    @Status nvarchar(255) OUTPUT\nAS\nBEGIN\n    SET NOCOUNT ON;\n",
                generator.GetCreateStoredProcedureScript("my]schema"));
            Assert.StartsWith("CREATE OR ALTER FUNCTION [my]]schema].[MyFuncName] (@Id int)\nRETURNS nvarchar(255)\n", generator.GetCreateFunctionScript("my]schema"));
            Assert.StartsWith("CREATE OR ALTER VIEW [my]]schema].[MyView]\nAS\nSELECT -- columns\n", generator.GetCreateViewScript("my]schema"));
            foreach (var script in new[] { generator.GetCreateStoredProcedureScript("dbo"), generator.GetCreateFunctionScript("dbo"), generator.GetCreateViewScript("dbo") })
            {
                Assert.EndsWith("\nGO\n", script);
                Assert.Single(SqlServerScriptSplitter.Split(script));
            }
        }

        [Fact]
        public void The_templates_refuse_an_empty_schema()
        {
            var generator = Generator();

            Assert.Throws<ArgumentException>(() => generator.GetCreateStoredProcedureScript(""));
            Assert.Throws<ArgumentException>(() => generator.GetCreateFunctionScript(""));
            Assert.Throws<ArgumentException>(() => generator.GetCreateViewScript(""));
            Assert.Throws<ArgumentException>(() => generator.GetCreateNewTableScript(""));
        }
    }
}
