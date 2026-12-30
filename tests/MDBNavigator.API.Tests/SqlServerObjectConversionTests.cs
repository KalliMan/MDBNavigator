using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Data.SqlClient;
using Npgsql;
using System.Net;
using System.Net.Http.Json;
using static MDBNavigator.API.Tests.Infrastructure.ConversionCalls;

namespace MDBNavigator.API.Tests
{
    // Convert to… between SQL Server and PostgreSQL, with everything that stops a conversion before the AI service is asked. The network
    // of the AI providers is a fake; the servers are real. The tests make their objects in databases of their own.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerObjectConversionTests : IClassFixture<AssistantAppFixture>
    {
        private readonly SqlServerAppFixture _fixture;
        private readonly AssistantAppFixture _app;

        public SqlServerObjectConversionTests(SqlServerAppFixture fixture, AssistantAppFixture app)
        {
            _fixture = fixture;
            _app = app;
            _app.Handler.Reset();
        }

        // A signed-in user with a connection to each server.
        private async Task<(ApiSession Session, string Sql, string Pg)> UserAsync()
        {
            var (session, _, _) = await _app.NewUserAsync();
            return (session, await _fixture.ConnectAsync(session), await session.ConnectAsync());
        }

        private static Place SqlPlace(string connection, string name, string database = SqlServerAppFixture.Database)
            => new(connection, database, "dbo", name);

        private static Place PgPlace(string connection, string name, string database = AppFixture.Database)
            => new(connection, database, "public", name);

        // A database of the test's own, in the PostgreSQL of the app.
        private async Task<string> PgDatabaseAsync(string script)
        {
            var name = $"conv_{Guid.NewGuid():N}";
            var builder = new NpgsqlConnectionStringBuilder
            {
                Host = _app.PgHost, Port = _app.PgPort, Username = AppFixture.PgUser, Password = AppFixture.PgPassword, Database = AppFixture.Database, Pooling = false
            };
            await ExecuteAsync(new NpgsqlConnection(builder.ConnectionString), $"create database {name}");
            builder.Database = name;
            await ExecuteAsync(new NpgsqlConnection(builder.ConnectionString), script);
            return name;
        }

        private static async Task ExecuteAsync(System.Data.Common.DbConnection connection, string sql)
        {
            await using (connection)
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync();
            }
        }

        private static async Task<string> TextAsync(System.Data.Common.DbConnection connection, string sql)
        {
            await using (connection)
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                return Convert.ToString(await command.ExecuteScalarAsync()) ?? "";
            }
        }

        private Task<string> PgTextAsync(string database, string sql) => TextAsync(new NpgsqlConnection(new NpgsqlConnectionStringBuilder
        {
            Host = _app.PgHost, Port = _app.PgPort, Username = AppFixture.PgUser, Password = AppFixture.PgPassword, Database = database, Pooling = false
        }.ConnectionString), sql);

        private Task<string> SqlTextAsync(string database, string sql) => TextAsync(new SqlConnection(new SqlConnectionStringBuilder
        {
            DataSource = $"{_fixture.Host},{_fixture.Port}", UserID = SqlServerAppFixture.SaUser, Password = SqlServerAppFixture.SaPassword,
            InitialCatalog = database, TrustServerCertificate = true, Pooling = false
        }.ConnectionString), sql);

        private async Task<string> SqlDatabaseAsync(params string[] batches)
        {
            var name = $"conv_{Guid.NewGuid():N}";
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = $"{_fixture.Host},{_fixture.Port}", UserID = SqlServerAppFixture.SaUser, Password = SqlServerAppFixture.SaPassword,
                InitialCatalog = "master", TrustServerCertificate = true, Pooling = false
            };
            await ExecuteAsync(new SqlConnection(builder.ConnectionString), $"CREATE DATABASE {name}");
            builder.InitialCatalog = name;
            foreach (var batch in batches)
            {
                await ExecuteAsync(new SqlConnection(builder.ConnectionString), batch);
            }
            return name;
        }

        [Fact]
        public async Task A_view_of_SQL_Server_goes_to_PostgreSQL()
        {
            var (session, sql, pg) = await UserAsync();
            using var signedIn = session;
            Answer(_app.Handler, "CREATE VIEW anything AS SELECT id, name FROM smoke_items", "Compare the order of the rows.");

            var dto = await PostAsync(session.Client, "convert", Body(SqlPlace(sql, "smoke_items_view"), PgPlace(pg, "from_sql_server"), "View"));

            Assert.Equal("CREATE VIEW \"public\".\"from_sql_server\" AS SELECT id, name FROM smoke_items", dto.Text("statement"));
            Assert.Equal("-- Converted from Microsoft SQL Server by Primary. Check it before you run it.\n-- Compare the order of the rows.\n"
                + "CREATE VIEW \"public\".\"from_sql_server\" AS SELECT id, name FROM smoke_items;", dto.Text("script"));
            Assert.Equal(["Check: Compare the order of the rows."], dto.Checks());
            Assert.Equal("Primary", dto.Text("provider"));
            Assert.Equal("", dto.Text("notConverted"));
            Assert.Equal("", dto.Text("whyNotCreate"));

            var sent = Assert.Single(_app.Handler.Requests);
            Assert.Equal(10000, sent.Body.GetProperty("max_tokens").GetInt32());
            var system = sent.Body.GetProperty("messages")[0].GetProperty("content").GetString()!;
            Assert.Contains("Rewrite the user's view from Microsoft SQL Server for PostgreSQL", system);
            Assert.Contains("with the name \"public\".\"from_sql_server\"", system);
            var message = sent.UserMessage;
            Assert.Contains("Source tables:\ndefault schemas: dbo\ntable dbo.smoke_items(id int", message);
            Assert.Contains("Target tables:\nsearch_path: public\ntable public.smoke_items(id integer", message);
            Assert.Contains("Definition:\nCREATE VIEW dbo.smoke_items_view AS SELECT id, name FROM dbo.smoke_items", message);
            // Nothing from a row and no password.
            Assert.DoesNotContain("'two'", message);
            Assert.DoesNotContain(SqlServerAppFixture.SaPassword, message);
            Assert.DoesNotContain(AppFixture.PgPassword + "\"", sent.Body.GetRawText());

            // Nothing of the definition or the statement is in the log.
            Assert.Empty(_app.Factory.Log.With("FROM dbo.smoke_items"));
            Assert.Empty(_app.Factory.Log.With("FROM smoke_items"));
        }

        [Fact]
        public async Task A_function_and_a_procedure_go_both_ways()
        {
            var (session, sql, pg) = await UserAsync();
            using var signedIn = session;
            var database = await PgDatabaseAsync("create function add_two(a int) returns int language sql as 'select a + 2'; create procedure do_nothing() language sql as 'select 1'");

            Answer(_app.Handler, "CREATE FUNCTION public.f(a int, b int) RETURNS int LANGUAGE sql AS $$ SELECT a + b $$");
            var toPg = await PostAsync(session.Client, "convert", Body(SqlPlace(sql, "smoke_add"), PgPlace(pg, "added", database), "Function"));
            Assert.StartsWith("CREATE FUNCTION \"public\".\"added\"(a int, b int)", toPg.Text("statement"));

            Answer(_app.Handler, "CREATE FUNCTION dbo.f(@a int) RETURNS int AS BEGIN RETURN @a + 2 END");
            var toSql = await PostAsync(session.Client, "convert", Body(PgPlace(pg, "add_two", database), SqlPlace(sql, "add_two"), "Function"));
            Assert.StartsWith("CREATE FUNCTION [dbo].[add_two](@a int)", toSql.Text("statement"));
            Assert.Contains("LANGUAGE sql", _app.Handler.Requests[^1].UserMessage);

            Answer(_app.Handler, "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN RETURN 1 END");
            var changed = await PostAsync(session.Client, "convert", Body(PgPlace(pg, "do_nothing", database), SqlPlace(sql, "do_nothing"), "Procedure"));
            Assert.Equal(["Changed: The procedure became a function."], changed.Checks());
        }

        [Fact]
        public async Task What_the_target_does_not_have_is_named()
        {
            var (session, sql, pg) = await UserAsync();
            using var signedIn = session;
            var database = await PgDatabaseAsync("create table only_here (id int); create view uses_it as select id from only_here");
            Answer(_app.Handler, "CREATE VIEW v AS SELECT id FROM only_here");

            var dto = await PostAsync(session.Client, "convert", Body(PgPlace(pg, "uses_it", database), SqlPlace(sql, "uses_it"), "View"));

            Assert.Equal(["Missing: The table \"only_here\" isn't in the target database."], dto.Checks());
        }

        [Fact]
        public async Task An_answer_that_is_not_one_create_statement_can_only_be_opened()
        {
            var (session, sql, pg) = await UserAsync();
            using var signedIn = session;
            Answer(_app.Handler, "CREATE VIEW v AS SELECT 1; DROP TABLE smoke_items");

            var dto = await PostAsync(session.Client, "convert", Body(SqlPlace(sql, "smoke_items_view"), PgPlace(pg, "two"), "View"));

            Assert.Equal("", dto.Text("statement"));
            Assert.Contains("isn't one CREATE statement for a view", dto.Text("whyNotCreate"));
            Assert.Contains("DROP TABLE smoke_items", dto.Text("script"));
            Assert.StartsWith("-- Converted from", dto.Text("script"));
        }

        [Fact]
        public async Task A_taken_name_needs_replace()
        {
            var (session, sql, pg) = await UserAsync();
            using var signedIn = session;
            var source = PgPlace(pg, "smoke_items_view");
            var target = SqlPlace(sql, "smoke_items_view");
            Answer(_app.Handler, "CREATE VIEW v AS SELECT id, name FROM dbo.smoke_items");

            var check = await PostAsync(session.Client, "check", Body(source, target, "View"));
            var refused = await PostAsync(session.Client, "convert", Body(source, target, "View"));

            Assert.Equal("view", check.Text("existingKind"));
            Assert.Equal("", check.Text("whyNotReplace"));
            Assert.False(check.GetProperty("mayBeCutOff").GetBoolean());
            Assert.Equal("dbo.smoke_items_view already exists (view). Use another name, or replace the existing one.", refused.Text("notConverted"));
            Assert.Empty(_app.Handler.Requests);

            var replaced = await PostAsync(session.Client, "convert", Body(source, target, "View", replace: true));
            Assert.Contains("CREATE OR ALTER VIEW [dbo].[smoke_items_view]", replaced.Text("script"));

            // A table is never replaced.
            var table = await PostAsync(session.Client, "convert", Body(source, SqlPlace(sql, "smoke_items"), "View", replace: true));
            Assert.Contains("It is a table", table.Text("notConverted"));
        }

        [Fact]
        public async Task Nothing_is_sent_and_no_request_is_used_for_what_cannot_be_converted()
        {
            var (session, sql, pg) = await UserAsync();
            using var signedIn = session;
            var encrypted = await SqlDatabaseAsync("CREATE PROCEDURE dbo.hidden WITH ENCRYPTION AS SELECT 'very-secret'");
            var longText = await PgDatabaseAsync($"create view long_view as select '{new string('x', 20_000)}' as x");

            var cases = new (object Body, string Why)[]
            {
                (Body(SqlPlace(sql, "hidden", encrypted), PgPlace(pg, "hidden"), "Procedure"), "The definition of [dbo].[hidden] is encrypted."),
                (Body(PgPlace(pg, "long_view", longText), SqlPlace(sql, "long_view"), "View"), "At most 20,000 can be converted."),
                (Body(PgPlace(pg, "smoke_items_view"), PgPlace(pg, "other"), "View"), "Both servers are PostgreSQL."),
                (Body(PgPlace(pg, "smoke_add"), SqlPlace(sql, "other"), "Function"), "public.smoke_add has 2 definitions with different parameters."),
                (Body(SqlPlace(sql, "smoke_items_view"), SqlPlace(sql, "other"), "View"), "Both servers are Microsoft SQL Server."),
                (Body(PgPlace(pg, "smoke_items_view"), SqlPlace(sql, new string('n', 129)), "View"), "The name is too long"),
            };
            foreach (var (body, why) in cases)
            {
                var dto = await PostAsync(session.Client, "convert", body);
                Assert.Contains(why, dto.Text("notConverted"));
                Assert.Equal("", dto.Text("script"));
            }
            Assert.Empty(_app.Handler.Requests);
            // check says nothing of a definition that can't be read.
            var check = await PostAsync(session.Client, "check", Body(SqlPlace(sql, "hidden", encrypted), PgPlace(pg, "hidden"), "Procedure"));
            Assert.False(check.GetProperty("mayBeCutOff").GetBoolean());

            // None of them counted: the whole allowance is still there.
            Answer(_app.Handler, "CREATE VIEW v AS SELECT 1 AS x");
            for (var i = 0; i < AssistantAppFixture.RequestsPerUserPerDay; i++)
            {
                await PostAsync(session.Client, "convert", Body(PgPlace(pg, "smoke_items_view"), SqlPlace(sql, "counted"), "View"));
            }
            await session.Client.PostAsJsonAsync("/api/objectConversion/convert", Body(PgPlace(pg, "smoke_items_view"), SqlPlace(sql, "counted"), "View"))
                .ShouldBeAsync(HttpStatusCode.TooManyRequests);
        }

        [Fact]
        public async Task A_cut_off_answer_has_no_script_and_counts()
        {
            var (session, sql, pg) = await UserAsync();
            using var signedIn = session;
            var body = Body(PgPlace(pg, "smoke_items_view"), SqlPlace(sql, "cut"), "View");
            _app.Handler.Answer(FakeAssistantHandler.PrimaryHost, () => FakeAssistantHandler.Completion("```sql\nCREATE VIEW v AS SELECT 1\n```", "length"));

            var dto = await PostAsync(session.Client, "convert", body);

            Assert.Equal("The AI's answer was cut off, so there is no script. The limit is 10,000 tokens (Assistant:ConvertMaxAnswerTokens on the server).",
                dto.Text("notConverted"));
            Assert.Equal("", dto.Text("script"));
            Assert.Equal("", dto.Text("statement"));

            // A closed block alone is no proof that the answer is whole.
            _app.Handler.Answer(FakeAssistantHandler.PrimaryHost, "```sql\nCREATE VIEW v AS SELECT 1\n```");
            Assert.Contains("cut off", (await PostAsync(session.Client, "convert", body)).Text("notConverted"));

            for (var i = 0; i < AssistantAppFixture.RequestsPerUserPerDay - 2; i++)
            {
                await PostAsync(session.Client, "convert", body);
            }
            await session.Client.PostAsJsonAsync("/api/objectConversion/convert", body).ShouldBeAsync(HttpStatusCode.TooManyRequests);
        }

        [Fact]
        public async Task A_timeout_is_said_and_a_failing_service_stays_unavailable_and_neither_counts()
        {
            var (session, sql, pg) = await UserAsync();
            using var signedIn = session;
            var body = Body(PgPlace(pg, "smoke_items_view"), SqlPlace(sql, "slow"), "View");
            foreach (var host in new[] { FakeAssistantHandler.PrimaryHost, FakeAssistantHandler.SecondaryHost })
            {
                _app.Handler.Answer(host, () => throw new TaskCanceledException());
            }

            for (var i = 0; i <= AssistantAppFixture.RequestsPerUserPerDay; i++)
            {
                var dto = await PostAsync(session.Client, "convert", body);
                Assert.Equal("The AI service didn't answer within 240 seconds, so there is no script. The time is Assistant:ConvertTimeoutSeconds on the server.",
                    dto.Text("notConverted"));
                Assert.Equal("", dto.Text("script"));
            }

            foreach (var host in new[] { FakeAssistantHandler.PrimaryHost, FakeAssistantHandler.SecondaryHost })
            {
                _app.Handler.Answer(host, () => new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }
            await session.Client.PostAsJsonAsync("/api/objectConversion/convert", body).ShouldBeAsync(HttpStatusCode.ServiceUnavailable);
        }

        [Fact]
        public async Task A_request_without_a_field_is_refused_and_another_users_connection_is_not_connected()
        {
            var (session, sql, pg) = await UserAsync();
            using var signedIn = session;
            var (other, _, _) = await _app.NewUserAsync();
            using var otherSignedIn = other;
            var body = Body(PgPlace(pg, "smoke_items_view"), SqlPlace(sql, "v"), "View");

            await session.Client.PostAsJsonAsync("/api/objectConversion/create", body).ShouldBeAsync(HttpStatusCode.BadRequest);
            await session.Client.PostAsJsonAsync("/api/objectConversion/create", CreateBody(PgPlace(pg, "v"), "View", " ")).ShouldBeAsync(HttpStatusCode.BadRequest);
            await session.Client.PostAsJsonAsync("/api/objectConversion/create", CreateBody(PgPlace(pg, " "), "View", "CREATE VIEW v AS SELECT 1")).ShouldBeAsync(HttpStatusCode.BadRequest);
            await session.Client.PostAsJsonAsync("/api/objectConversion/create", CreateBody(PgPlace(pg, "v"), "View", $"CREATE VIEW v AS SELECT '{new string('x', 100_000)}'"))
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            var notTheirs = await other.Client.PostAsJsonAsync("/api/objectConversion/create", CreateBody(PgPlace(pg, "v"), "View", "CREATE VIEW v AS SELECT 1"))
                .ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Equal("NotConnected", (await notTheirs.JsonAsync()).GetProperty("code").GetString());

            foreach (var route in new[] { "check", "convert" })
            {
                await session.Client.PostAsJsonAsync($"/api/objectConversion/{route}", new { kind = "View" }).ShouldBeAsync(HttpStatusCode.BadRequest);
                await session.Client.PostAsJsonAsync($"/api/objectConversion/{route}", Body(PgPlace(pg, "smoke_items_view"), SqlPlace(sql, " "), "View"))
                    .ShouldBeAsync(HttpStatusCode.BadRequest);
                await session.Client.PostAsJsonAsync($"/api/objectConversion/{route}", Body(PgPlace(pg, "smoke_items_view"), SqlPlace(sql, "v"), "Table"))
                    .ShouldBeAsync(HttpStatusCode.BadRequest);
                var refused = await other.Client.PostAsJsonAsync($"/api/objectConversion/{route}", body).ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.Equal("NotConnected", (await refused.JsonAsync()).GetProperty("code").GetString());
            }
            Assert.Empty(_app.Handler.Requests);
        }

        private const string PermissionsGone = "Permissions given on the old object are gone.";

        [Fact]
        public async Task PostgreSQL_creates_and_replaces()
        {
            var (session, _, pg) = await UserAsync();
            using var signedIn = session;
            var database = await PgDatabaseAsync("create table t (id int); insert into t values (7)");
            var view = PgPlace(pg, "Made View", database);
            var routine = PgPlace(pg, "made", database);

            (await CreateAsync(session.Client, view, "View", "CREATE VIEW v AS SELECT id FROM t")).ShouldBeCreated();
            Assert.Equal("7", await PgTextAsync(database, "select id from \"Made View\""));
            (await CreateAsync(session.Client, view, "View", "CREATE VIEW v AS SELECT id + 1 AS other FROM t", replace: true)).ShouldBeCreated(PermissionsGone);
            Assert.Equal("8", await PgTextAsync(database, "select other from \"Made View\""));

            // A procedure's conversion may give a function, and replaces what has the name, whatever its parameters are.
            (await CreateAsync(session.Client, routine, "Procedure", "CREATE PROCEDURE p(a int) LANGUAGE sql AS $$ INSERT INTO t VALUES (a); $$")).ShouldBeCreated();
            (await CreateAsync(session.Client, routine, "Procedure", "CREATE FUNCTION f(a int, b int) RETURNS int LANGUAGE sql AS $$ SELECT a + b $$", replace: true))
                .ShouldBeCreated(PermissionsGone);
            Assert.Equal("5", await PgTextAsync(database, "select made(2, 3)"));

            // The old function is still there when the new one fails.
            (await CreateAsync(session.Client, routine, "Function", "CREATE FUNCTION f() RETURNS int LANGUAGE sql AS $$ SELECT x FROM not_there $$", replace: true))
                .ShouldHaveFailed("not_there");
            Assert.Equal("5", await PgTextAsync(database, "select made(2, 3)"));
        }

        [Fact]
        public async Task SQL_Server_creates_and_replaces()
        {
            var (session, sql, _) = await UserAsync();
            using var signedIn = session;
            var database = await SqlDatabaseAsync("CREATE TABLE dbo.t (id int); INSERT INTO dbo.t VALUES (7); CREATE USER somebody WITHOUT LOGIN");
            var view = SqlPlace(sql, "made_view", database);
            var routine = SqlPlace(sql, "made", database);
            const string Grants = "SELECT COUNT(*) FROM sys.database_permissions WHERE major_id = OBJECT_ID('dbo.made')";

            (await CreateAsync(session.Client, view, "View", "CREATE VIEW v AS SELECT id FROM dbo.t")).ShouldBeCreated();
            (await CreateAsync(session.Client, view, "View", "CREATE VIEW v AS SELECT id + 1 AS other FROM dbo.t", replace: true)).ShouldBeCreated();
            Assert.Equal("8", await SqlTextAsync(database, "SELECT other FROM dbo.made_view"));

            (await CreateAsync(session.Client, routine, "Function", "CREATE FUNCTION f() RETURNS int AS BEGIN RETURN 1 END")).ShouldBeCreated();
            await SqlTextAsync(database, "GRANT EXECUTE ON dbo.made TO somebody");
            // Altered, so the permission stays.
            (await CreateAsync(session.Client, routine, "Function", "CREATE FUNCTION f() RETURNS int AS BEGIN RETURN 2 END", replace: true)).ShouldBeCreated();
            Assert.Equal("2", await SqlTextAsync(database, "SELECT dbo.made()"));
            Assert.Equal("1", await SqlTextAsync(database, Grants));

            // One of another type needs a DROP, which the failing CREATE behind it undoes.
            (await CreateAsync(session.Client, routine, "Function", "CREATE FUNCTION f() RETURNS TABLE AS RETURN (SELECT x FROM dbo.not_there)", replace: true))
                .ShouldHaveFailed("not_there");
            Assert.Equal("2", await SqlTextAsync(database, "SELECT dbo.made()"));
            Assert.Equal("1", await SqlTextAsync(database, Grants));
            (await CreateAsync(session.Client, routine, "Function", "CREATE FUNCTION f() RETURNS TABLE AS RETURN (SELECT id FROM dbo.t)", replace: true)).ShouldBeCreated(PermissionsGone);
            Assert.Equal("7", await SqlTextAsync(database, "SELECT id FROM dbo.made()"));
            Assert.Equal("0", await SqlTextAsync(database, Grants));
        }

        [Fact]
        public async Task A_second_statement_a_taken_name_and_a_table_run_nothing()
        {
            var (session, sql, pg) = await UserAsync();
            using var signedIn = session;
            var pgDatabase = await PgDatabaseAsync("create table t (id int); create view old_view as select 1 as x");
            var sqlDatabase = await SqlDatabaseAsync("CREATE TABLE dbo.t (id int)");

            foreach (var (place, statement) in new[]
            {
                (PgPlace(pg, "v", pgDatabase), "CREATE VIEW v AS SELECT 1; DROP TABLE t"),
                (SqlPlace(sql, "v", sqlDatabase), "CREATE VIEW v AS SELECT 1 AS x\nGO\nDROP TABLE dbo.t"),
                (PgPlace(pg, "v", pgDatabase), "DROP TABLE t")
            })
            {
                await session.Client.PostAsJsonAsync("/api/objectConversion/create", CreateBody(place, "View", statement)).ShouldBeAsync(HttpStatusCode.BadRequest);
            }

            const string View = "CREATE VIEW very_secret_view AS SELECT 2 AS x";
            (await CreateAsync(session.Client, PgPlace(pg, "old_view", pgDatabase), "View", View)).ShouldHaveFailed("public.old_view already exists. It was made after the check.");
            (await CreateAsync(session.Client, PgPlace(pg, "t", pgDatabase), "View", View, replace: true)).ShouldHaveFailed("It is a table");
            (await CreateAsync(session.Client, PgPlace(pg, "broken", pgDatabase), "View", "CREATE VIEW v AS SELECT 'very_secret_value'::int AS x")).ShouldHaveFailed("very_secret_value");
            Assert.Equal("1", await PgTextAsync(pgDatabase, "select x from old_view"));
            Assert.Equal("0", await PgTextAsync(pgDatabase, "select count(*) from t"));
            Assert.Equal("0", await SqlTextAsync(sqlDatabase, "SELECT COUNT(*) FROM dbo.t"));

            // Neither the statement nor the server's words about it are in the log.
            Assert.NotEmpty(_app.Factory.Log.With("Creating a converted object failed"));
            Assert.Empty(_app.Factory.Log.With("very_secret"));
        }
    }
}
