using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.MySql;
using System.Net;
using System.Net.Sockets;

namespace MDBNavigator.API.Tests
{
    // The proof that the scripts are right: the objects of one database are scripted, the scripts run in an empty one the way the app
    // runs them (its splitter and its runner), and the server's own text of both is the same. Like MySqlRunnerTests, directly against
    // the fixture's server. Each test makes its two databases and drops them. Written once, run against both servers.
    public abstract class MySqlScriptRoundTripTests : IAsyncLifetime
    {
        private const string Source = "scripts_source";
        private const string Target = "scripts_target";
        private const string ExecuteUser = "scripts_execute";
        private const string ExecutePassword = "Scripts-execute-1";

        private const string Objects = $$""""
            CREATE TABLE parent (id int NOT NULL PRIMARY KEY, n varchar(20) COMMENT 'it''s a "c" \\ back; semi $$');
            CREATE TABLE child (id int NOT NULL AUTO_INCREMENT PRIMARY KEY, pid int, other int, CONSTRAINT fk1 FOREIGN KEY (pid) REFERENCES parent (id) ON DELETE CASCADE,
                CONSTRAINT fk2 FOREIGN KEY (other) REFERENCES smoke.smoke_items (id)) AUTO_INCREMENT=500;
            CREATE TABLE all_types (id bigint unsigned NOT NULL AUTO_INCREMENT PRIMARY KEY, t tinyint(1), b bit(5) DEFAULT b'101', d decimal(10,2) DEFAULT 1.5,
                dt datetime(3) DEFAULT CURRENT_TIMESTAMP(3) ON UPDATE CURRENT_TIMESTAMP(3), y year, e enum('a','b''c','d;e') DEFAULT 'a', s set('x','y') DEFAULT 'x,y', j json, g geometry,
                bl blob, vb varbinary(10) DEFAULT 0xff00fe, c char(3) CHARACTER SET latin1 COLLATE latin1_bin, v int GENERATED ALWAYS AS (t * 2) VIRTUAL,
                st int GENERATED ALWAYS AS (t + 1) STORED, u varchar(36) DEFAULT (uuid()), CONSTRAINT ck CHECK (d > 0), KEY kb (bl(10))) COMMENT='tab''le; -- x\n/* y */';
            CREATE TABLE only_generated (a int AS (1) VIRTUAL, b int AS (2) STORED);
            CREATE TABLE with_triggers (a int);
            CREATE TRIGGER `b``before` BEFORE INSERT ON with_triggers FOR EACH ROW SET NEW.a = 1;
            CREATE TRIGGER a_after AFTER INSERT ON with_triggers FOR EACH ROW SET @x = NEW.a;
            CREATE TABLE other_triggers (a int);
            CREATE TRIGGER other_table_trigger BEFORE INSERT ON other_triggers FOR EACH ROW SET NEW.a = 2;
            CREATE TABLE parts (a int NOT NULL, b date) PARTITION BY RANGE (a) (PARTITION p0 VALUES LESS THAN (10), PARTITION p1 VALUES LESS THAN MAXVALUE);
            CREATE TABLE `a``b.c d"e'f;g$$?@xé漢\z` (`c``;1` int, `q?@p` int, `n
            l` int);
            DELIMITER //
            CREATE PROCEDURE plain(in a int, out b varchar(20)) COMMENT 'x''y\\z' BEGIN DECLARE x int DEFAULT 5; SELECT 'it''s $$ ; \' "', "q;`", n FROM parent; -- c
             /* z ; */ SET b = 'é漢🙂'; END//
            CREATE PROCEDURE ends_with_a_comment() SELECT 1 -- tail
            //
            CREATE FUNCTION same(a int) RETURNS int DETERMINISTIC RETURN a//
            CREATE PROCEDURE same() SQL SECURITY INVOKER SELECT '$1$', '$$'//
            CREATE PROCEDURE `p``b.c d"e'f;g$$?@xé漢\z`() SELECT 1//
            SET sql_mode = 'ANSI_QUOTES,PIPES_AS_CONCAT'//
            CREATE PROCEDURE ansi() BEGIN SELECT "n" || 'x;' AS "a""b" FROM "parent"; END//
            SET sql_mode = DEFAULT//
            CREATE DEFINER = '{{ExecuteUser}}'@'%' PROCEDURE of_another_user() SELECT 1//
            CREATE VIEW plain_view AS SELECT same(id) AS x, n FROM parent WHERE n <> 'a\\b''c;d"
            e'//
            SET sql_mode = 'NO_BACKSLASH_ESCAPES'//
            CREATE PROCEDURE no_escapes() BEGIN SELECT 'C:\'; SELECT 2; END//
            """";

        private readonly MySqlServerFixture _fixture;

        protected MySqlScriptRoundTripTests(MySqlServerFixture fixture) => _fixture = fixture;

        // What only this server has: the statements, and the tables and routines they make.
        protected abstract string OwnObjects { get; }
        protected abstract string[] OwnTables { get; }
        protected abstract string[] OwnRoutines { get; }

        private string[] Tables => ["parent", "child", "all_types", "only_generated", "parts", "a`b.c d\"e'f;g$$?@xé漢\\z", .. OwnTables];
        private string[] Routines => ["plain", "ends_with_a_comment", "of_another_user", "same", "p`b.c d\"e'f;g$$?@xé漢\\z", "ansi", .. OwnRoutines];

        // SET NAMES: the client in MySQL's container doesn't take the script for UTF-8 by itself.
        public Task InitializeAsync() => _fixture.RunScriptAsync("SET NAMES utf8mb4;\n" + Drops + $"""
            CREATE DATABASE {Source}; CREATE DATABASE {Target};
            CREATE USER '{ExecuteUser}'@'%' IDENTIFIED BY '{ExecutePassword}'; GRANT SELECT, EXECUTE, CREATE ROUTINE, ALTER ROUTINE ON {Source}.* TO '{ExecuteUser}'@'%';
            USE {Source};
            {OwnObjects}
            {Objects}
            """);

        public Task DisposeAsync() => _fixture.RunScriptAsync(Drops);

        private static string Drops => $"DROP DATABASE IF EXISTS {Source}; DROP DATABASE IF EXISTS {Target}; DROP USER IF EXISTS '{ExecuteUser}'@'%';\n";

        private async Task<IDatabaseClient> ConnectAsync(string database, string user = MySqlServerFixture.RootUser, string password = MySqlServerFixture.RootPassword)
        {
            var settings = new ConnectionSettings
            {
                ServerType = ServerType.MySQL,
                ServerName = _fixture.Host,
                Port = _fixture.Port,
                UserName = user,
                Password = password,
                DatabaseName = database
            };
            var addresses = await Dns.GetHostAddressesAsync(_fixture.Host);
            return await new MySqlProvider().ConnectAsync(settings, addresses.OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork).Take(1).ToList(), database);
        }

        // A run of the app: a connection of its own. Returns how many statements ran and the rows.
        private async Task<(int Statements, List<object?[]> Rows)> RunAsync(string database, string script)
        {
            await using var client = await ConnectAsync(database);
            var statements = 0;
            var rows = new List<object?[]>();
            await foreach (var item in client.Queries.StreamQuery(script, 100))
            {
                if (item is StatementFinished)
                {
                    statements++;
                }
                else if (item is QueryBatch batch)
                {
                    rows.AddRange(batch.Rows.Select(row => row.ToArray()));
                }
            }
            return (statements, rows);
        }

        [Fact]
        public async Task The_scripts_make_the_same_objects_in_another_database()
        {
            await using var source = await ConnectAsync(Source);
            await using var target = await ConnectAsync(Target);

            foreach (var table in Tables)
            {
                var script = await source.Scripts.GetCreateTableScript(Source, table);
                await RunAsync(Target, script);
                Assert.Equal(script, await target.Scripts.GetCreateTableScript(Target, table));
            }
            foreach (var routine in Routines)
            {
                var script = await source.Scripts.GetProcedureDefinition(Source, routine);
                await RunAsync(Target, script);
                Assert.Equal(script, await target.Scripts.GetProcedureDefinition(Target, routine));
            }
            var view = await source.Scripts.GetViewDefinition(Source, "plain_view");
            await RunAsync(Target, view);
            Assert.Equal(view, await target.Scripts.GetViewDefinition(Target, "plain_view"));
        }

        [Fact]
        public async Task A_definition_runs_in_its_own_database()
        {
            await using var source = await ConnectAsync(Source);

            await RunAsync(Source, await source.Scripts.GetViewDefinition(Source, "plain_view"));
            foreach (var routine in Routines)
            {
                var script = await source.Scripts.GetProcedureDefinition(Source, routine);
                // As the comment on MySQL says.
                await RunAsync(Source, script.Replace("\n-- DROP ", "\nDROP "));
                Assert.Equal(script, await source.Scripts.GetProcedureDefinition(Source, routine));
            }
        }

        [Fact]
        public async Task Another_users_routine_says_so()
        {
            await using var source = await ConnectAsync(Source);

            Assert.Contains("-- Its DEFINER is another user, ", await source.Scripts.GetProcedureDefinition(Source, "of_another_user"));
        }

        // What the table has and the script doesn't make, named: its own triggers only, in order.
        [Fact]
        public async Task A_tables_triggers_are_named()
        {
            await using var source = await ConnectAsync(Source);

            var script = await source.Scripts.GetCreateTableScript(Source, "with_triggers");

            Assert.StartsWith("-- The table has more than this script makes: triggers `a_after`, `b``before`.\nCREATE TABLE `with_triggers` (", script);
            Assert.DoesNotContain("other_table_trigger", script);
        }

        // The server lists triggers only to a user with the TRIGGER privilege, so this user's script can't say that there are any.
        [Fact]
        public async Task A_user_without_the_TRIGGER_privilege_gets_no_line_about_triggers()
        {
            await using var client = await ConnectAsync(Source, ExecuteUser, ExecutePassword);

            var script = await client.Scripts.GetCreateTableScript(Source, "with_triggers");

            Assert.StartsWith("CREATE TABLE `with_triggers` (", script);
        }

        // Made with NO_BACKSLASH_ESCAPES, which this server's sessions don't have: the splitter would read 'C:\' wrongly.
        [Fact]
        public async Task A_text_the_app_cannot_split_runs_nothing()
        {
            await using var source = await ConnectAsync(Source);

            var script = await source.Scripts.GetProcedureDefinition(Source, "no_escapes");

            Assert.Contains("-- Shown as a comment: ", script);
            Assert.Contains("\n-- BEGIN SELECT 'C:\\'; SELECT 2; END\n", script);
            Assert.Equal(0, (await RunAsync(Target, script)).Statements);
        }

        [Theory]
        [InlineData("child")]
        [InlineData("all_types")]
        [InlineData("only_generated")]
        [InlineData("a`b.c d\"e'f;g$$?@xé漢\\z")]
        public async Task An_insert_and_the_first_rows(string table)
        {
            await using var source = await ConnectAsync(Source);

            Assert.Equal(1, (await RunAsync(Source, await source.Scripts.GetInsertTableScript(Source, table))).Statements);
            Assert.Single((await RunAsync(Source, source.Scripts.GetTopNTableRecordsScript(Source, table, 100))).Rows);
        }

        [Fact]
        public async Task The_templates_run_as_they_are()
        {
            await using var target = await ConnectAsync(Target);
            var scripts = target.Scripts;

            foreach (var script in new[]
            {
                scripts.GetCreateNewTableScript(Target), scripts.GetCreateStoredProcedureScript(Target),
                scripts.GetCreateFunctionScript(Target), scripts.GetCreateViewScript(Target)
            })
            {
                Assert.Equal(1, (await RunAsync(Target, script)).Statements);
            }
            var (_, rows) = await RunAsync(Target, "CALL `MyProcName`(7, @status); SELECT @status, `MyFuncName`(5); SELECT * FROM `MyView`; INSERT INTO `MyTable` VALUES (DEFAULT)");
            Assert.Equal(3, rows.Count);
            Assert.Equal(["SUCCESS", "SUCCESS 5"], rows[1]);

            foreach (var script in new[]
            {
                scripts.GetDropTableScript(Target, "MyTable"), scripts.GetDropViewScript(Target, "MyView"),
                await scripts.GetDropProcedureScript(Target, "MyProcName"), await scripts.GetDropProcedureScript(Target, "MyFuncName")
            })
            {
                Assert.Equal(1, (await RunAsync(Target, script)).Statements);
            }
            Assert.Equal(0, await _fixture.ScalarAsync($"select (select count(*) from information_schema.tables where table_schema = '{Target}') + (select count(*) from information_schema.routines where routine_schema = '{Target}')"));
        }

        [Fact]
        public async Task A_procedure_and_a_function_of_one_name_are_dropped_together()
        {
            await using var source = await ConnectAsync(Source);

            var script = await source.Scripts.GetDropProcedureScript(Source, "same");

            Assert.Equal("-- `same` is a procedure and a function: both are here.\nDROP PROCEDURE `same`;\nDROP FUNCTION `same`;", script);
            Assert.Equal(2, (await RunAsync(Source, script)).Statements);
        }

        // The tree lists a routine for a user who may run it; the server then gives no text.
        [Fact]
        public async Task A_user_who_may_only_run_a_routine_is_told_what_is_missing()
        {
            await using var client = await ConnectAsync(Source, ExecuteUser, ExecutePassword);

            Assert.Equal("-- The definition of the procedure `plain` is not shown: this user isn't its owner (DEFINER) and needs the "
                + $"{(_fixture.IsMariaDb ? "SHOW CREATE ROUTINE" : "SHOW_ROUTINE")} privilege.\n", await client.Scripts.GetProcedureDefinition(Source, "plain"));
        }

        [Fact]
        public async Task A_view_of_the_server_itself_is_explained()
        {
            await using var client = await ConnectAsync("information_schema");

            Assert.Equal("-- The definition of the view `INNODB_TRX` is not shown: it is one of the server's own and has none.\n",
                await client.Scripts.GetViewDefinition("information_schema", "INNODB_TRX"));
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => client.Scripts.GetViewDefinition("information_schema", "no_such_view"));
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlScriptRoundTripTestsOnMySql : MySqlScriptRoundTripTests
    {
        public MySqlScriptRoundTripTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }

        protected override string OwnObjects => """
            CREATE TABLE own (a int DEFAULT 5 INVISIBLE, p point NOT NULL SRID 0, n int NOT NULL, SPATIAL KEY (p), KEY hidden (n) INVISIBLE, CONSTRAINT ck2 CHECK (n > 0) NOT ENFORCED);
            """;
        protected override string[] OwnTables => ["own"];
        protected override string[] OwnRoutines => [];
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlScriptRoundTripTestsOnMariaDb : MySqlScriptRoundTripTests
    {
        public MySqlScriptRoundTripTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }

        protected override string OwnObjects => """
            CREATE TABLE own (a int NOT NULL, hidden int INVISIBLE DEFAULT 5, u uuid DEFAULT uuid(), s timestamp(6) GENERATED ALWAYS AS ROW START, e timestamp(6) GENERATED ALWAYS AS ROW END,
                PERIOD FOR SYSTEM_TIME (s, e), PRIMARY KEY (a)) WITH SYSTEM VERSIONING;
            DELIMITER //
            CREATE AGGREGATE FUNCTION total(x int) RETURNS int BEGIN DECLARE t int DEFAULT 0; DECLARE CONTINUE HANDLER FOR NOT FOUND RETURN t; LOOP FETCH GROUP NEXT ROW; SET t = t + x; END LOOP; END//
            DELIMITER ;
            """;
        protected override string[] OwnTables => ["own"];
        protected override string[] OwnRoutines => ["total"];
    }
}
