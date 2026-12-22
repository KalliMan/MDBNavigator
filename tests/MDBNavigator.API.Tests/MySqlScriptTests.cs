using MDBNavigator.API.Tests.Infrastructure;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The script endpoints on MySQL and MariaDB; mirrors SqlServerScriptTests, against the fixture's objects. That the scripts make
    // the same objects again is MySqlScriptRoundTripTests. Written once, run against both servers.
    public abstract class MySqlScriptTests
    {
        private const string QuotedTable = "`Mixed ``Case```";
        private static readonly string QuotedTableQuery = $"schema=smoke&table={Uri.EscapeDataString("Mixed `Case`")}";
        private const string OtherUser = "-- Its DEFINER is another user, so only an administrator may run this. Without the DEFINER clause you become the owner.\n";

        private readonly MySqlServerFixture _fixture;

        protected MySqlScriptTests(MySqlServerFixture fixture) => _fixture = fixture;

        // Who made the fixture's objects. The tests connect as root@%. The fixture runs its scripts with the client in the container,
        // which signs in over TCP on MySQL (the same account) and over the socket on MariaDB (another one).
        private string Definer => _fixture.IsMariaDb ? "`root`@`localhost`" : "`root`@`%`";
        private string DefinerComment => _fixture.IsMariaDb ? OtherUser : "";

        private async Task<string> ScriptAsync(string route, string query, HttpStatusCode expected = HttpStatusCode.OK, object? body = null)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, body);

            var response = await session.Client.GetAsync($"/api/databaseCommand/{route}/{connectionId}?database={MySqlServerFixture.Database}&{query}")
                .ShouldBeAsync(expected);

            return await response.Content.ReadAsStringAsync();
        }

        [Theory]
        [InlineData("tableRecordsScript", "schema=smoke&table=smoke_items&recordsNumber=100", "SELECT * FROM `smoke_items` LIMIT 100;")]
        [InlineData("tableRecordsScript", "schema=smoke&table=smoke_items&recordsNumber=-1", "SELECT * FROM `smoke_items`;")]
        [InlineData("createNewTableScript", "schema=smoke", "CREATE TABLE `MyTable`\n(\n    `Id` int NOT NULL AUTO_INCREMENT,\n    PRIMARY KEY (`Id`)\n);")]
        [InlineData("dropTableScript", "schema=smoke&table=smoke_items", "DROP TABLE `smoke_items`;")]
        [InlineData("insertTableScript", "schema=smoke&table=smoke_items", "INSERT INTO `smoke_items` (`id`, `name`, `note`)\nVALUES (DEFAULT, DEFAULT, DEFAULT);")]
        // Without twice, which is generated.
        [InlineData("insertTableScript", "schema=smoke&table=schema_types",
            "INSERT INTO `schema_types` (`id`, `big`, `flag`, `code`, `mood`, `amount`, `made`, `doc`, `item_id`, `other_a`, `other_b`)\n"
            + "VALUES (DEFAULT, DEFAULT, DEFAULT, DEFAULT, DEFAULT, DEFAULT, DEFAULT, DEFAULT, DEFAULT, DEFAULT, DEFAULT);")]
        [InlineData("dropProcedureScript", "schema=smoke&name=smoke_noop", "DROP PROCEDURE `smoke_noop`;")]
        [InlineData("dropProcedureScript", "schema=smoke&name=smoke_add", "DROP FUNCTION `smoke_add`;")]
        [InlineData("dropViewScript", "schema=smoke&name=smoke_items_view", "DROP VIEW `smoke_items_view`;")]
        public async Task Script_endpoints_return_the_script(string route, string query, string expected)
        {
            Assert.Equal(expected, await ScriptAsync(route, query));
        }

        [Theory]
        [InlineData("createStoredProcedureScript", "DELIMITER $$\nCREATE PROCEDURE `MyProcName`(")]
        [InlineData("createFunctionScript", "DELIMITER $$\nCREATE FUNCTION `MyFuncName`(")]
        [InlineData("createViewScript", "CREATE OR REPLACE VIEW `MyView` AS\n")]
        public async Task Templates(string route, string expected)
        {
            Assert.StartsWith(expected, await ScriptAsync(route, "schema=smoke"));
        }

        [Fact]
        public async Task A_tables_definition()
        {
            var script = await ScriptAsync("createTableScript", "schema=smoke&table=smoke_items");

            // MariaDB writes int(11), MySQL int. The collation at the end is the server's.
            Assert.StartsWith("CREATE TABLE `smoke_items` (\n  `id` int", script);
            Assert.Contains("\n  `name` varchar(50) NOT NULL,\n", script);
            Assert.Contains("\n  PRIMARY KEY (`id`)\n) ENGINE=InnoDB ", script);
            Assert.EndsWith(";\n", script);
        }

        [Fact]
        public async Task A_views_definition()
        {
            Assert.Equal(DefinerComment + $"CREATE OR REPLACE ALGORITHM=UNDEFINED DEFINER={Definer} SQL SECURITY DEFINER VIEW `smoke_items_view` AS "
                + "select `smoke_items`.`id` AS `id`,`smoke_items`.`name` AS `name` from `smoke_items`;\n",
                await ScriptAsync("viewDefinition", "schema=smoke&name=smoke_items_view"));
        }

        // MySQL can't replace a routine, MariaDB can.
        [Fact]
        public async Task A_procedures_definition()
        {
            var (drop, create) = _fixture.IsMariaDb
                ? ("", "CREATE OR REPLACE")
                : ("-- MySQL can't replace it: in the same database, drop it first. That also removes the privileges given on it,\n"
                    + "-- and if the CREATE then fails, it is gone.\n-- DROP PROCEDURE IF EXISTS `smoke_noop`;\n", "CREATE");

            // A routine always says the mode it was made with, also when it is the session's.
            var mode = await RoutineModeAsync("smoke_noop");
            Assert.Equal(drop + DefinerComment + $"SET @old_sql_mode = @@sql_mode, sql_mode = '{mode}';\nDELIMITER $$\n{create} DEFINER={Definer} PROCEDURE `smoke_noop`()\nSELECT 1\n$$\nDELIMITER ;\n"
                + "SET sql_mode = @old_sql_mode;\n", await ScriptAsync("procedureDefinition", "schema=smoke&name=smoke_noop"));
        }

        [Fact]
        public async Task A_functions_definition()
        {
            var script = await ScriptAsync("procedureDefinition", "schema=smoke&name=smoke_add");

            Assert.Contains($"DEFINER={Definer} FUNCTION `smoke_add`(a int, b int) RETURNS int", script);
            Assert.Contains($"SET @old_sql_mode = @@sql_mode, sql_mode = '{await RoutineModeAsync("smoke_add")}';\nDELIMITER $$\n", script);
            Assert.EndsWith("\n    DETERMINISTIC\nRETURN a + b\n$$\nDELIMITER ;\nSET sql_mode = @old_sql_mode;\n", script);
        }

        private Task<string> RoutineModeAsync(string routine)
            => _fixture.TextAsync($"select SQL_MODE from information_schema.ROUTINES where ROUTINE_SCHEMA = '{MySqlServerFixture.Database}' and ROUTINE_NAME = '{routine}'");

        [Theory]
        [InlineData("dropTableScript", "", $"DROP TABLE {QuotedTable};")]
        [InlineData("tableRecordsScript", "&recordsNumber=5", $"SELECT * FROM {QuotedTable} LIMIT 5;")]
        [InlineData("insertTableScript", "", $"INSERT INTO {QuotedTable} (`Order Id`, `No\"te`)\nVALUES (DEFAULT, DEFAULT);")]
        public async Task Names_are_quoted(string route, string query, string expected)
        {
            Assert.Equal(expected, await ScriptAsync(route, QuotedTableQuery + query));
        }

        [Theory]
        [InlineData("createTableScript", "schema=smoke&table=no_such_table")]
        [InlineData("createTableScript", "schema=smoke&table=smoke_items_view")]
        [InlineData("insertTableScript", "schema=smoke&table=no_such_table")]
        [InlineData("procedureDefinition", "schema=smoke&name=no_such_routine")]
        [InlineData("procedureDefinition", "schema=smoke&name=smoke_items_view")]
        [InlineData("dropProcedureScript", "schema=smoke&name=no_such_routine")]
        [InlineData("viewDefinition", "schema=smoke&name=no_such_view")]
        [InlineData("viewDefinition", "schema=smoke&name=smoke_items")]
        public async Task An_object_that_does_not_exist_answers_404(string route, string query)
        {
            await ScriptAsync(route, query, HttpStatusCode.NotFound);
        }

        [Theory]
        [InlineData("dropTableScript", "schema=smoke&table=%20")]
        [InlineData("dropTableScript", "schema=schema_other&table=ref_t")]
        [InlineData("createTableScript", "schema=schema_other&table=ref_t")]
        [InlineData("createViewScript", "schema=schema_other")]
        public async Task An_empty_name_and_another_schema_than_the_database_answer_400(string route, string query)
        {
            await ScriptAsync(route, query, HttpStatusCode.BadRequest);
        }

        [Fact]
        public async Task A_user_who_may_not_see_a_definition_is_told_what_is_missing()
        {
            var limited = _fixture.ConnectBody(MySqlServerFixture.LimitedUser, MySqlServerFixture.LimitedPassword);
            var reader = _fixture.ConnectBody(MySqlServerFixture.ReaderUser, MySqlServerFixture.ReaderPassword);

            Assert.Equal("-- The definition of the table `smoke_items` is not shown: this user needs a privilege on the whole table, for example SELECT.\n",
                await ScriptAsync("createTableScript", "schema=smoke&table=smoke_items", body: limited));
            Assert.Equal("-- The definition of the view `smoke_items_view` is not shown: this user needs the SHOW VIEW and SELECT privileges on it.\n",
                await ScriptAsync("viewDefinition", "schema=smoke&name=smoke_items_view", body: reader));
            // Only the columns this user has a right on.
            Assert.Equal("INSERT INTO `smoke_items` (`id`)\nVALUES (DEFAULT);",
                await ScriptAsync("insertTableScript", "schema=smoke&table=smoke_items", body: limited));
            // Without EXECUTE the server says that there is no such routine.
            await ScriptAsync("procedureDefinition", "schema=smoke&name=smoke_noop", HttpStatusCode.NotFound, reader);
            Assert.Contains("Error 1142 (42000): ",
                await ScriptAsync("insertTableScript", "schema=smoke&table=schema_types", HttpStatusCode.BadRequest, limited));
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlScriptTestsOnMySql : MySqlScriptTests
    {
        public MySqlScriptTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlScriptTestsOnMariaDb : MySqlScriptTests
    {
        public MySqlScriptTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
