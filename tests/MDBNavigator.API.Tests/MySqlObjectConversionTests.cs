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
