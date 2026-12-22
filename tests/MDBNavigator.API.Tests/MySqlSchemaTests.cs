using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The tree's objects on MySQL and MariaDB; mirrors SqlServerSchemaTests. The sample objects come from MySqlServerFixture.
    // Written once, run against both servers; where they differ, the expected values pick by IsMariaDb.
    public abstract class MySqlSchemaTests
    {
        private readonly MySqlServerFixture _fixture;

        protected MySqlSchemaTests(MySqlServerFixture fixture) => _fixture = fixture;

        private object Reader => _fixture.ConnectBody(MySqlServerFixture.ReaderUser, MySqlServerFixture.ReaderPassword);

        private object Limited => _fixture.ConnectBody(MySqlServerFixture.LimitedUser, MySqlServerFixture.LimitedPassword);

        // A fresh user and connection per fact; returns the body of the GET.
        private async Task<JsonElement> GetAsync(Func<string, string> route, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, body);
            return await (await session.Client.GetAsync("/api/databaseSchema/" + route(connectionId)).ShouldBeAsync(expected)).JsonAsync();
        }

        private Task<JsonElement> DefinitionAsync(string table, object? body = null)
            => GetAsync(id => $"tableDefinition/{id}?database=smoke&schema=smoke&table={Uri.EscapeDataString(table)}", body);

        private static (string Name, string Type)[] Constraints(JsonElement definition)
            => definition.GetProperty("constraints").EnumerateArray()
                .Select(constraint => (constraint.GetProperty("constraintName").GetString()!, constraint.GetProperty("constraintType").GetString()!))
                .ToArray();

        // A DBA sets sql_select_limit for people's own queries. What the app reads itself must be whole.
        [Fact]
        public async Task A_servers_row_limit_shortens_nothing_that_the_app_reads()
        {
            var server = new MySqlCopyServer(_fixture.Host, _fixture.Port, _fixture.IsMariaDb);
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            // Another session besides the app's, for the list of them.
            await using var other = server.Root(MySqlServerFixture.Database);
            await other.OpenAsync();
            await using var limit = await server.WithGlobalAsync("sql_select_limit", "1");
            var connectionId = await _fixture.ConnectAsync(session);
            Task<HttpResponseMessage> SendAsync(string path) => session.Client.GetAsync("/api/" + path).ShouldBeAsync(HttpStatusCode.OK);
            async Task<JsonElement> ReadAsync(string path) => await (await SendAsync(path)).JsonAsync();

            var tables = (await ReadAsync($"databaseSchema/tables/{connectionId}?database=smoke")).GetProperty("tables").Strings("name");
            Assert.Contains("smoke_items", tables);
            Assert.Contains("schema_types", tables);
            var definition = await ReadAsync($"databaseSchema/tableDefinition/{connectionId}?database=smoke&schema=smoke&table=schema_types");
            Assert.Equal(12, definition.GetProperty("columns").GetArrayLength());
            var script = await SendAsync($"databaseCommand/insertTableScript/{connectionId}?database=smoke&schema=smoke&table=smoke_items");
            Assert.Equal("INSERT INTO `smoke_items` (`id`, `name`, `note`)\nVALUES (DEFAULT, DEFAULT, DEFAULT);", await script.Content.ReadAsStringAsync());
            var diagram = await ReadAsync($"databaseSchema/diagram/{connectionId}?database=smoke");
            Assert.True(diagram.GetProperty("tables").GetArrayLength() > 1 && diagram.GetProperty("foreignKeys").GetArrayLength() > 1, diagram.ToString());
            var completion = await ReadAsync($"databaseSchema/completion/{connectionId}?database=smoke");
            var relation = completion.GetProperty("relations").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "smoke_items");
            Assert.Equal(["id", "name", "note"], relation.GetProperty("columns").Strings("name"));
            var sizes = await ReadAsync($"serverActivity/tableSizes/{connectionId}?database=smoke");
            Assert.True(sizes.GetProperty("tables").GetArrayLength() > 1, sizes.ToString());
            var sessions = await ReadAsync($"serverActivity/sessions/{connectionId}");
            Assert.True(sessions.GetProperty("sessions").GetArrayLength() > 1, sessions.ToString());
        }

        [Fact]
        public async Task Databases_lists_them_by_name_with_the_servers_own_last()
        {
            var databases = (await GetAsync(id => $"databases/{id}")).GetProperty("databases");

            Assert.Equal(["schema_other", "smoke", "information_schema", "mysql", "performance_schema", "sys"], databases.Strings("name"));
            Assert.Equal(databases.Strings("name"), databases.Strings("internalId"));
        }

        [Fact]
        public async Task Databases_lists_only_those_the_user_has_a_right_in()
        {
            var names = (await GetAsync(id => $"databases/{id}", Reader)).GetProperty("databases").Strings("name");

            Assert.Contains("smoke", names);
            Assert.DoesNotContain("schema_other", names);
            Assert.DoesNotContain("mysql", names);
        }

        [Fact]
        public async Task Tables_lists_those_of_the_database_by_name_each_in_the_schema_of_that_name()
        {
            var tables = (await GetAsync(id => $"tables/{id}?database=smoke")).GetProperty("tables");

            // MariaDB: the table with history is a table; its sequence is not. MySQL: the table with an index on an expression.
            Assert.Equal(_fixture.IsMariaDb
                    ? ["Mixed `Case`", "schema_same_name", "schema_types", "schema_versioned", "smoke_items"]
                    : ["Mixed `Case`", "schema_functional", "schema_same_name", "schema_types", "smoke_items"],
                tables.Strings("name"));
            Assert.All(tables.Strings("databaseSchema"), schema => Assert.Equal("smoke", schema));
        }

        [Fact]
        public async Task Views_lists_them_by_name()
        {
            var views = (await GetAsync(id => $"views/{id}?database=smoke")).GetProperty("views");

            Assert.Equal(["schema_sort_a", "schema_sort_b", "smoke_items_view"], views.Strings("name"));
        }

        [Fact]
        public async Task Functions_and_procedures_have_their_types()
        {
            var functions = (await GetAsync(id => $"functions/{id}?database=smoke")).GetProperty("procedures");
            var procedures = (await GetAsync(id => $"storedProcedures/{id}?database=smoke")).GetProperty("procedures");

            Assert.Equal(["smoke_add"], functions.Strings("name"));
            Assert.Equal(2, functions[0].GetProperty("procedureType").GetInt32());
            Assert.Equal(["smoke_noop"], procedures.Strings("name"));
            Assert.Equal(1, procedures[0].GetProperty("procedureType").GetInt32());
        }

        // Two databases whose names differ only in case, as a Linux server allows. MariaDB compares the schema of information_schema.ROUTINES
        // ignoring case once the query has an ORDER BY, so each list held the routines of both (MySQL didn't). The databases are
        // dropped again, also when the test fails: the test of the database list expects exactly those of the sample schema.
        [Fact]
        public async Task Routines_of_databases_whose_names_differ_only_in_case_are_not_mixed_up()
        {
            const string drop = "DROP DATABASE IF EXISTS casecheck; DROP DATABASE IF EXISTS CaseCheck;";
            await _fixture.RunScriptAsync(drop);
            try
            {
                await _fixture.RunScriptAsync("""
                    CREATE DATABASE casecheck;
                    CREATE DATABASE CaseCheck;
                    CREATE PROCEDURE casecheck.p_low() SELECT 1;
                    CREATE FUNCTION casecheck.f_low() RETURNS int DETERMINISTIC RETURN 1;
                    CREATE PROCEDURE CaseCheck.p_UP() SELECT 2;
                    CREATE FUNCTION CaseCheck.f_UP() RETURNS int DETERMINISTIC RETURN 2;
                    """);

                async Task<string[]> ListAsync(string route, string database, string property)
                    => (await GetAsync(id => $"{route}/{id}?database={database}")).GetProperty(property).EnumerateArray()
                        .Select(item => $"{item.GetProperty("databaseSchema").GetString()}.{item.GetProperty("name").GetString()}").ToArray();

                Assert.Equal(["casecheck.p_low"], await ListAsync("storedProcedures", "casecheck", "procedures"));
                Assert.Equal(["casecheck.f_low"], await ListAsync("functions", "casecheck", "procedures"));
                Assert.Equal(["CaseCheck.p_UP"], await ListAsync("storedProcedures", "CaseCheck", "procedures"));
                Assert.Equal(["CaseCheck.f_UP"], await ListAsync("functions", "CaseCheck", "procedures"));
            }
            finally
            {
                await _fixture.RunScriptAsync(drop);
            }
        }

        [Fact]
        public async Task Information_schema_has_views_and_no_tables()
        {
            var tables = (await GetAsync(id => $"tables/{id}?database=information_schema")).GetProperty("tables");
            var views = (await GetAsync(id => $"views/{id}?database=information_schema")).GetProperty("views");

            Assert.Empty(tables.EnumerateArray());
            Assert.NotEmpty(views.EnumerateArray());
        }

        [Fact]
        public async Task A_tables_columns_have_the_full_type_and_no_length()
        {
            var columns = (await DefinitionAsync("schema_types")).GetProperty("columns");

            Assert.Equal(_fixture.IsMariaDb
                    ? ["int(10) unsigned", "bigint(20) unsigned", "tinyint(1)", "varchar(10)", "enum('A','b''c')", "decimal(10,2)", "datetime(3)", "longtext", "decimal(12,2)", "int(11)", "int(11)", "int(11)"]
                    : ["int unsigned", "bigint unsigned", "tinyint(1)", "varchar(10)", "enum('A','b''c')", "decimal(10,2)", "datetime(3)", "json", "decimal(12,2)", "int", "int", "int"],
                columns.Strings("dataType"));
            Assert.Equal(["id", "code"],
                columns.EnumerateArray().Where(column => !column.GetProperty("isNullable").GetBoolean()).Select(column => column.GetProperty("columnName").GetString()));
            // Null is a JSON null, not a missing property.
            Assert.All(columns.EnumerateArray(), column => Assert.Equal(JsonValueKind.Null, column.GetProperty("maxLength").ValueKind));
        }

        [Fact]
        public async Task A_tables_indexes_list_the_primary_key_first_and_a_unique_index_as_type_3()
        {
            var indexes = (await DefinitionAsync("schema_types")).GetProperty("indexes").EnumerateArray()
                .Select(index => (index.GetProperty("indexName").GetString()!, index.GetProperty("isUnique").GetBoolean(), index.GetProperty("indexType").GetInt32()));

            Assert.Equal([("PRIMARY", true, 2), ("UQ_code", true, 3), ("FK_item", false, 0), ("FK_other", false, 0), ("IX_made", false, 0)], indexes);
        }

        // The same list for the user who may only read: MariaDB's own TABLE_CONSTRAINTS would be empty for them, so the reader
        // asks other views there.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_tables_constraints_are_the_same_for_a_reader_as_for_root(bool asReader)
        {
            (string, string)[] expected = [("PRIMARY", "PRIMARY KEY"), ("UQ_code", "UNIQUE"), ("FK_item", "FOREIGN KEY"), ("FK_other", "FOREIGN KEY"), ("CK_amount", "CHECK")];
            // MariaDB checks a json column's contents, with a constraint named like the column.
            if (_fixture.IsMariaDb)
            {
                expected = [.. expected, ("doc", "CHECK")];
            }

            Assert.Equal(expected, Constraints(await DefinitionAsync("schema_types", asReader ? Reader : null)));
        }

        [Fact]
        public async Task Two_constraints_can_have_the_same_name()
            => Assert.Equal([("x", "UNIQUE"), ("x", "FOREIGN KEY")], Constraints(await DefinitionAsync("schema_same_name")));

        [Fact]
        public async Task A_name_with_a_backtick_and_columns_with_spaces_and_quotes_work()
        {
            var columns = (await DefinitionAsync("Mixed `Case`")).GetProperty("columns");

            Assert.Equal(["Order Id", "No\"te"], columns.Strings("columnName"));
        }

        [Fact]
        public async Task A_missing_table_gives_three_empty_lists()
        {
            var definition = await DefinitionAsync("nope");

            foreach (var list in new[] { "columns", "indexes", "constraints" })
            {
                Assert.Empty(definition.GetProperty(list).EnumerateArray());
            }
        }

        [Fact]
        public async Task A_user_with_a_right_on_one_column_sees_only_that_table_and_column()
        {
            var tables = (await GetAsync(id => $"tables/{id}?database=smoke", Limited)).GetProperty("tables");
            var columns = (await DefinitionAsync("smoke_items", Limited)).GetProperty("columns");

            Assert.Equal(["smoke_items"], tables.Strings("name"));
            Assert.Equal(["id"], columns.Strings("columnName"));
        }

        [Fact]
        public async Task A_database_the_user_has_no_right_on_is_refused_when_asked_for_its_tables()
        {
            var body = _fixture.ConnectBody(MySqlServerFixture.NothingUser, MySqlServerFixture.NothingPassword, databaseName: null);

            var error = await GetAsync(id => $"tables/{id}?database=smoke", body, HttpStatusCode.BadRequest);

            Assert.Equal("Error 1044 (42000): Access denied for user 'schema_nothing'@'%' to database 'smoke'", error.GetProperty("message").GetString());
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlSchemaTestsOnMySql : MySqlSchemaTests
    {
        private readonly MySqlAppFixture _fixture;

        public MySqlSchemaTestsOnMySql(MySqlAppFixture fixture) : base(fixture) => _fixture = fixture;

        // MySQL only, because MariaDB has no indexes on an expression.
        [Fact]
        public async Task An_index_on_an_expression_is_listed()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.GetAsync($"/api/databaseSchema/tableDefinition/{connectionId}?database=smoke&schema=smoke&table=schema_functional")
                .ShouldBeAsync(HttpStatusCode.OK);

            Assert.Equal(["IX_lower"], (await response.JsonAsync()).GetProperty("indexes").Strings("indexName"));
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlSchemaTestsOnMariaDb : MySqlSchemaTests
    {
        public MySqlSchemaTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
