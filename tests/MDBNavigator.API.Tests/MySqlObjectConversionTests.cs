using MDBNavigator.API.Tests.Infrastructure;
using MySqlConnector;
using static MDBNavigator.API.Tests.Infrastructure.ConversionCalls;

namespace MDBNavigator.API.Tests
{
    // Convert to… between MySQL or MariaDB and PostgreSQL. The network of the AI providers is a fake. Written once, run against both.
    public abstract class MySqlObjectConversionTests
    {
        private readonly MySqlServerFixture _fixture;
        private readonly AssistantAppFixture _app;

        protected MySqlObjectConversionTests(MySqlServerFixture fixture, AssistantAppFixture app)
        {
            _fixture = fixture;
            _app = app;
            _app.Handler.Reset();
        }

        private string Product => _fixture.IsMariaDb ? "MariaDB" : "MySQL";

        private async Task<(ApiSession Session, string MySql, string Pg)> UserAsync()
        {
            var (session, _, _) = await _app.NewUserAsync();
            return (session, await _fixture.ConnectAsync(session), await session.ConnectAsync());
        }

        private static Place MySqlPlace(string connection, string name, string database = MySqlServerFixture.Database) => new(connection, database, database, name);

        private static Place PgPlace(string connection, string name) => new(connection, AppFixture.Database, "public", name);

        // A database of the test's own, so that the shared one stays as it is.
        private async Task<string> DatabaseAsync(params string[] statements)
        {
            var name = $"conv_{Guid.NewGuid():N}";
            var builder = new MySqlConnectionStringBuilder
            {
                Server = _fixture.Host, Port = (uint)_fixture.Port, UserID = MySqlServerFixture.RootUser, Password = MySqlServerFixture.RootPassword, Pooling = false
            };
            await using var connection = new MySqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            foreach (var statement in statements.Prepend($"USE {name}").Prepend($"CREATE DATABASE {name}"))
            {
                await using var command = new MySqlCommand(statement, connection);
                await command.ExecuteNonQueryAsync();
            }
            return name;
        }

        [Fact]
        public async Task A_function_goes_to_PostgreSQL_without_its_definer()
        {
            var (session, mySql, pg) = await UserAsync();
            using var signedIn = session;
            Answer(_app.Handler, "CREATE FUNCTION f(a int, b int) RETURNS int LANGUAGE sql AS $$ SELECT a + b $$");

            var dto = await PostAsync(session.Client, "convert", Body(MySqlPlace(mySql, "smoke_add"), PgPlace(pg, "from_mysql"), "Function"));

            Assert.StartsWith("CREATE FUNCTION \"public\".\"from_mysql\"(a int, b int)", dto.Text("statement"));
            var sent = Assert.Single(_app.Handler.Requests);
            Assert.Contains("It was made with the sql_mode ", sent.UserMessage);
            Assert.Contains("CREATE FUNCTION `smoke_add`", sent.UserMessage);
            Assert.DoesNotContain("DEFINER=", sent.Body.GetRawText());
            Assert.DoesNotContain("root", sent.UserMessage);
            Assert.DoesNotContain(MySqlServerFixture.RootPassword, sent.Body.GetRawText());
            Assert.Empty(_app.Factory.Log.With("CREATE FUNCTION"));
        }

        [Fact]
        public async Task A_view_goes_both_ways()
        {
            var (session, mySql, pg) = await UserAsync();
            using var signedIn = session;

            Answer(_app.Handler, "CREATE VIEW v AS SELECT id, name FROM smoke_items");
            var toPg = await PostAsync(session.Client, "convert", Body(MySqlPlace(mySql, "smoke_items_view"), PgPlace(pg, "from_mysql_view"), "View"));
            Assert.Equal("CREATE VIEW \"public\".\"from_mysql_view\" AS SELECT id, name FROM smoke_items", toPg.Text("statement"));
            Assert.DoesNotContain("DEFINER=", _app.Handler.Requests[^1].UserMessage);

            var toMySql = await PostAsync(session.Client, "convert", Body(PgPlace(pg, "smoke_items_view"), MySqlPlace(mySql, "from_pg_view"), "View"));
            Assert.Equal("CREATE VIEW `from_pg_view` AS SELECT id, name FROM smoke_items", toMySql.Text("statement"));
            Assert.EndsWith("CREATE VIEW `from_pg_view` AS SELECT id, name FROM smoke_items;", toMySql.Text("script"));
        }

        [Fact]
        public async Task A_procedure_stands_between_delimiter_lines()
        {
            var (session, mySql, pg) = await UserAsync();
            using var signedIn = session;
            Answer(_app.Handler, "CREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END;");

            var dto = await PostAsync(session.Client, "convert", Body(PgPlace(pg, "smoke_noop"), MySqlPlace(mySql, "from_pg"), "Procedure"));

            Assert.Contains("DELIMITER $$\nCREATE PROCEDURE `from_pg`() BEGIN SELECT 1; SELECT 2; END\n$$\nDELIMITER ;\n", dto.Text("script"));
            Assert.NotEqual("", dto.Text("statement"));
            Assert.Equal("", dto.Text("whyNotCreate"));
        }

        [Fact]
        public async Task The_same_product_is_refused_and_a_name_of_a_routine_is_taken_for_both_kinds()
        {
            var (session, mySql, pg) = await UserAsync();
            using var signedIn = session;
            var database = await DatabaseAsync("CREATE PROCEDURE both_kinds() SELECT 1", "CREATE FUNCTION both_kinds() RETURNS int DETERMINISTIC RETURN 1");

            var same = await PostAsync(session.Client, "convert", Body(MySqlPlace(mySql, "smoke_add"), MySqlPlace(mySql, "other", database), "Function"));
            var check = await PostAsync(session.Client, "check", Body(PgPlace(pg, "smoke_noop"), MySqlPlace(mySql, "both_kinds", database), "Procedure"));
            var one = await PostAsync(session.Client, "check", Body(PgPlace(pg, "smoke_noop"), MySqlPlace(mySql, "smoke_add"), "Procedure"));

            Assert.Equal($"Both servers are {Product}. Use Query Definition and run the script on the other one.", same.Text("notConverted"));
            Assert.Equal("A procedure and a function have this name.", check.Text("whyNotReplace"));
            Assert.Equal("function", one.Text("existingKind"));
            Assert.Empty(_app.Handler.Requests);
        }

        private const string PermissionsGone = "Permissions given on the old object are gone.";

        private Task<string> DefinitionAsync(string database, string name)
            => _fixture.TextAsync($"SELECT GROUP_CONCAT(ROUTINE_TYPE, ' ', ROUTINE_DEFINITION, ' ', DEFINER) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = '{database}' AND ROUTINE_NAME LIKE '{name}'");

        [Fact]
        public async Task Create_makes_the_object_and_replaces_it()
        {
            var (session, mySql, _) = await UserAsync();
            using var signedIn = session;
            var database = await DatabaseAsync("CREATE TABLE t (id int)", "INSERT INTO t VALUES (7)");
            var view = MySqlPlace(mySql, "made_view", database);
            var routine = MySqlPlace(mySql, "made", database);

            (await CreateAsync(session.Client, view, "View", "CREATE VIEW v AS SELECT id FROM t")).ShouldBeCreated();
            (await CreateAsync(session.Client, view, "View", "CREATE VIEW v AS SELECT id + 1 AS other FROM t", replace: true)).ShouldBeCreated();
            Assert.Equal(8, await _fixture.ScalarAsync($"SELECT other FROM {database}.made_view"));

            (await CreateAsync(session.Client, routine, "Function", "CREATE FUNCTION f(a int) RETURNS int DETERMINISTIC BEGIN SET a = a + 1; RETURN a; END")).ShouldBeCreated();
            Assert.Equal(3, await _fixture.ScalarAsync($"SELECT {database}.made(2)"));
            (await CreateAsync(session.Client, routine, "Function", "CREATE FUNCTION f(a int) RETURNS int DETERMINISTIC BEGIN SET a = a * 5; RETURN a; END", replace: true))
                .ShouldBeCreated(_fixture.IsMariaDb ? "" : PermissionsGone);
            Assert.Equal(10, await _fixture.ScalarAsync($"SELECT {database}.made(2)"));

            // One of the other kind: the function goes, and nothing is left of the name that MySQL's check used.
            (await CreateAsync(session.Client, routine, "Function", "CREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END", replace: true)).ShouldBeCreated(PermissionsGone);
            Assert.Equal("PROCEDURE BEGIN SELECT 1; SELECT 2; END root@%", await DefinitionAsync(database, "%"));
        }

        [Fact]
        public async Task A_replacement_that_fails_leaves_the_old_object()
        {
            var (session, mySql, _) = await UserAsync();
            using var signedIn = session;
            var database = await DatabaseAsync("CREATE FUNCTION old_one() RETURNS int DETERMINISTIC RETURN 5", "CREATE VIEW old_view AS SELECT 5 AS x");
            var routine = MySqlPlace(mySql, "old_one", database);
            var before = await DefinitionAsync(database, "%");

            (await CreateAsync(session.Client, routine, "Function", "CREATE FUNCTION f() RETURNS int DETERMINISTIC BEGIN SET nope = 1; RETURN 1; END", replace: true)).ShouldHaveFailed("nope");
            (await CreateAsync(session.Client, MySqlPlace(mySql, "old_view", database), "View", "CREATE VIEW v AS SELECT x FROM not_there", replace: true)).ShouldHaveFailed("not_there");
            (await CreateAsync(session.Client, routine, "Function", "CREATE FUNCTION f() RETURNS int DETERMINISTIC RETURN 6")).ShouldHaveFailed("already exists. It was made after the check.");
            // The check doesn't find this, only running it does: under the other name, while the old one is still there.
            (await CreateAsync(session.Client, routine, "Function", $"CREATE FUNCTION f() RETURNS int DETERMINISTIC COMMENT '{new string('x', 70_000)}' RETURN 6", replace: true))
                .ShouldHaveFailed(_fixture.IsMariaDb ? "Cannot create stored routine" : "too long");

            Assert.Equal(before, await DefinitionAsync(database, "%"));
            Assert.Equal(5, await _fixture.ScalarAsync($"SELECT x FROM {database}.old_view"));
        }

        // Its quotes follow another sql_mode, so the app shows its definition only as a comment, which puts nothing back.
        [Fact]
        public async Task A_routine_that_could_not_be_put_back_is_not_replaced()
        {
            var (session, mySql, _) = await UserAsync();
            using var signedIn = session;
            var database = await DatabaseAsync("SET SESSION sql_mode = 'NO_BACKSLASH_ESCAPES'", """CREATE PROCEDURE odd() SELECT 'a\'""");
            var place = MySqlPlace(mySql, "odd", database);
            const string Statement = "CREATE PROCEDURE p() SELECT 6";

            var dto = await CreateAsync(session.Client, place, "Procedure", Statement, replace: true);

            dto.ShouldHaveFailed("The app can't run its definition, so it couldn't be put back if the new one fails.");
            Assert.Contains("'a", await DefinitionAsync(database, "odd"));
        }

        [Theory]
        [InlineData("CREATE PROCEDURE p() BEGIN SELECT 1; END; DROP TABLE t")]
        [InlineData("CREATE PROCEDURE p() SELECT 1 AS begin; DROP TABLE t; SELECT 2 AS end")]
        [InlineData("CREATE PROCEDURE p() BEGIN SELECT 1; END /*! ; DROP TABLE t */")]
        [InlineData("CREATE FUNCTION f() RETURNS int DETERMINISTIC BEGIN RETURN 1; END; DROP TABLE t")]
        public async Task A_second_statement_behind_a_routine_never_runs(string statement)
        {
            var (session, mySql, _) = await UserAsync();
            using var signedIn = session;
            var database = await DatabaseAsync("CREATE TABLE t (id int)");

            (await CreateAsync(session.Client, MySqlPlace(mySql, "made", database), "Procedure", statement)).ShouldHaveFailed("1064");

            Assert.Equal(0, await _fixture.ScalarAsync($"SELECT COUNT(*) FROM {database}.t"));
            Assert.Equal("", await DefinitionAsync(database, "%"));
        }

        // Quotes and backslashes reach the server as they are, and pass the check, which gets the text as a parameter.
        [Fact]
        public async Task An_object_belongs_to_the_connected_user_and_keeps_its_text()
        {
            var (session, _, _) = await UserAsync();
            using var signedIn = session;
            var database = await DatabaseAsync("CREATE USER IF NOT EXISTS conv_maker@'%' IDENTIFIED BY 'Conv-maker-1'");
            await _fixture.TextAsync($"GRANT ALL ON {database}.* TO conv_maker@'%'");
            var connection = await _fixture.ConnectAsync(session, _fixture.ConnectBody("conv_maker", "Conv-maker-1", database));

            (await CreateAsync(session.Client, MySqlPlace(connection, "made", database), "Procedure", """CREATE PROCEDURE p() BEGIN SELECT CONCAT('it''s ', "a\\b;"); END"""))
                .ShouldBeCreated();

            Assert.Equal("""it's a\b;""", await _fixture.TextAsync($"CALL {database}.made()"));
            Assert.EndsWith(" conv_maker@%", await DefinitionAsync(database, "made"));
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlObjectConversionTestsOnMySql : MySqlObjectConversionTests, IClassFixture<AssistantAppFixture>
    {
        public MySqlObjectConversionTestsOnMySql(MySqlAppFixture fixture, AssistantAppFixture app) : base(fixture, app)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlObjectConversionTestsOnMariaDb : MySqlObjectConversionTests, IClassFixture<AssistantAppFixture>
    {
        public MySqlObjectConversionTestsOnMariaDb(MariaDbAppFixture fixture, AssistantAppFixture app) : base(fixture, app)
        {
        }
    }
}
