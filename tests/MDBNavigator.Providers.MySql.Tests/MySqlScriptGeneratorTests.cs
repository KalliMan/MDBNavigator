using MySqlConnector;

namespace MDBNavigator.Providers.MySql.Tests
{
    // The scripts that need no server. The others are MySqlScriptTests and MySqlScriptRoundTripTests (API tests).
    public class MySqlScriptGeneratorTests
    {
        // Never opened: the scripts below only ask for its database.
        private static MySqlScriptGenerator Generator(string database = "shop")
            => new(new MySqlConnection($"Server=127.0.0.1;Database={database}"), new MySqlServerInfo(false, new Version(8, 4, 13)));

        [Theory]
        [InlineData(100, "SELECT * FROM `or``der` LIMIT 100;")]
        [InlineData(0, "SELECT * FROM `or``der` LIMIT 0;")]
        [InlineData(-1, "SELECT * FROM `or``der`;")]
        [InlineData(null, "SELECT * FROM `or``der`;")]
        public void Records(int? count, string expected)
        {
            Assert.Equal(expected, Generator().GetTopNTableRecordsScript("shop", "or`der", count));
        }

        // A name can't leave its backticks. The rename script reads the server: MySqlDatabaseScriptTests (API tests).
        [Theory]
        [InlineData("a`b", "`a``b`")]
        [InlineData("a\"b]c", "`a\"b]c`")]
        [InlineData("a\nDROP TABLE t", "`a\nDROP TABLE t`")]
        public void The_drop_database_script_keeps_a_name_in_its_backticks(string name, string quoted)
        {
            Assert.EndsWith($"\nDROP DATABASE {quoted};", Generator().GetDropDatabaseScript(name));
        }

        [Fact]
        public void An_empty_database_name_is_refused()
        {
            Assert.Throws<ArgumentException>(() => Generator().GetDropDatabaseScript(""));
        }

        [Fact]
        public void Drops()
        {
            Assert.Equal("DROP TABLE `a.b`;", Generator().GetDropTableScript("shop", "a.b"));
            Assert.Equal("DROP VIEW `a``b`;", Generator().GetDropViewScript("shop", "a`b"));
        }

        [Fact]
        public void Templates()
        {
            Assert.Equal("CREATE TABLE `MyTable`\n(\n    `Id` int NOT NULL AUTO_INCREMENT,\n    PRIMARY KEY (`Id`)\n);", Generator().GetCreateNewTableScript("shop"));
            Assert.StartsWith("CREATE OR REPLACE VIEW `MyView` AS\n", Generator().GetCreateViewScript("shop"));
            Assert.StartsWith("DELIMITER $$\nCREATE PROCEDURE `MyProcName`(", Generator().GetCreateStoredProcedureScript("shop"));
            Assert.StartsWith("DELIMITER $$\nCREATE FUNCTION `MyFuncName`(", Generator().GetCreateFunctionScript("shop"));
        }

        [Fact]
        public void A_routine_template_is_one_statement()
        {
            var rules = new MySqlScriptRules(BackslashEscapes: true, AnsiQuotes: false, IsMariaDb: false);

            Assert.EndsWith("END", Assert.Single(MySqlScriptSplitter.Split(Generator().GetCreateStoredProcedureScript("shop"), rules)).Text);
            Assert.EndsWith("END", Assert.Single(MySqlScriptSplitter.Split(Generator().GetCreateFunctionScript("shop"), rules)).Text);
        }

        [Fact]
        public void An_insert_names_every_column_it_gets()
        {
            Assert.Equal("INSERT INTO `t` (`a`, `b c`)\nVALUES (DEFAULT, DEFAULT);", MySqlScriptGenerator.InsertScript("`t`", ["`a`", "`b c`"]));
            Assert.Equal("INSERT INTO `t` () VALUES ();", MySqlScriptGenerator.InsertScript("`t`", []));
        }

        [Theory]
        [InlineData("", false)]
        [InlineData("auto_increment", false)]
        [InlineData("INVISIBLE", false)]
        [InlineData("DEFAULT_GENERATED", false)]
        [InlineData("DEFAULT_GENERATED on update CURRENT_TIMESTAMP(3)", false)]
        [InlineData("VIRTUAL GENERATED", true)]
        [InlineData("STORED GENERATED", true)]
        [InlineData("STORED GENERATED, INVISIBLE", true)]
        public void Computed_columns_are_left_out(string extra, bool computed)
        {
            Assert.Equal(computed, MySqlScriptGenerator.IsComputed(extra));
        }

        // The database is the schema, and the scripts don't name it: another one would give a script for the wrong object.
        [Fact]
        public async Task Another_schema_than_the_database_is_refused()
        {
            var generator = Generator();

            Assert.Equal("schema", Assert.Throws<ArgumentException>(() => generator.GetDropTableScript("other", "t")).ParamName);
            Assert.Equal("schema", Assert.Throws<ArgumentException>(() => generator.GetCreateNewTableScript("other")).ParamName);
            Assert.Equal("schema", Assert.Throws<ArgumentException>(() => generator.GetCreateViewScript("")).ParamName);
            await Assert.ThrowsAsync<ArgumentException>(() => generator.GetInsertTableScript("other", "t"));
            await Assert.ThrowsAsync<ArgumentException>(() => generator.GetProcedureDefinition("other", "p"));
            // lower_case_table_names: the list and the connection may spell it differently.
            Assert.Equal("DROP TABLE `t`;", generator.GetDropTableScript("SHOP", "t"));
        }
    }
}
