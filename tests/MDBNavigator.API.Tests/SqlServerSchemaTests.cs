using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The tree's objects on MS SQL Server; mirrors SchemaTests. The sample objects come from SqlServerAppFixture's SampleSchema.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerSchemaTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerSchemaTests(SqlServerAppFixture fixture) => _fixture = fixture;

        // A fresh user and connection per fact; returns the successful response of the GET.
        private async Task<HttpResponseMessage> GetAsync(Func<string, string> route, object? body = null)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, body);
            return await session.Client.GetAsync(route(connectionId)).ShouldBeAsync(HttpStatusCode.OK);
        }

        // Each item as "schema.name".
        private static string[] Names(JsonElement array)
            => array.EnumerateArray().Select(item => $"{item.GetProperty("databaseSchema").GetString()}.{item.GetProperty("name").GetString()}").ToArray();

        private static JsonElement Column(JsonElement columns, string name)
            => columns.EnumerateArray().Single(column => column.GetProperty("columnName").GetString() == name);

        // Null is a JSON null, not a missing property.
        private static int? Length(JsonElement column)
        {
            var value = column.GetProperty("maxLength");
            return value.ValueKind == JsonValueKind.Null ? null : value.GetInt32();
        }

        [Fact]
        public async Task Databases_lists_the_online_ones_newest_first_without_model()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/databases/{id}");

            var databases = (await response.JsonAsync()).GetProperty("databases");
            var names = databases.Strings("name");
            Assert.Contains("smoke", names);
            Assert.Contains("master", names);
            Assert.Contains("msdb", names);
            Assert.Contains("tempdb", names);
            Assert.Contains("schema_closed", names);
            Assert.DoesNotContain("model", names);
            Assert.DoesNotContain("schema_offline", names);

            var ids = databases.Strings("internalId").Select(int.Parse).ToList();
            Assert.Equal(ids.OrderByDescending(id => id), ids);
        }

        [Fact]
        public async Task Databases_lists_only_those_the_login_may_open()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/databases/{id}",
                _fixture.ConnectBody(SqlServerAppFixture.LimitedUser, SqlServerAppFixture.LimitedPassword));

            var names = (await response.JsonAsync()).GetProperty("databases").Strings("name");
            Assert.Contains("smoke", names);
            Assert.Contains("master", names);
            Assert.Contains("msdb", names);
            Assert.Contains("tempdb", names);
            Assert.DoesNotContain("schema_closed", names);
        }

        // A user of one database only, as the public demo's reader is: no other database can be opened.
        [Fact]
        public async Task Databases_lists_only_its_own_for_a_contained_user()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/databases/{id}",
                _fixture.ConnectBody(SqlServerAppFixture.ContainedUser, SqlServerAppFixture.ContainedPassword, SqlServerAppFixture.ContainedDatabase));

            Assert.Equal([SqlServerAppFixture.ContainedDatabase], (await response.JsonAsync()).GetProperty("databases").Strings("name"));
        }

        [Fact]
        public async Task Tables_come_sorted_by_schema_and_name()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/tables/{id}?database=smoke");

            Assert.Equal(
                ["dbo.schema_sort_a", "dbo.schema_sort_b", "dbo.schema_types", "dbo.smoke_items", "Smoke \"Quoted].Mixed Case"],
                Names((await response.JsonAsync()).GetProperty("tables")));
        }

        [Fact]
        public async Task Views_come_sorted_by_schema_and_name()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/views/{id}?database=smoke");

            Assert.Equal(
                ["dbo.schema_sort_view_a", "dbo.schema_sort_view_b", "dbo.smoke_items_view"],
                Names((await response.JsonAsync()).GetProperty("views")));
        }

        [Fact]
        public async Task Functions_lists_every_kind_of_function()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/functions/{id}?database=smoke");

            var functions = (await response.JsonAsync()).GetProperty("procedures");
            Assert.Equal(["dbo.smoke_add", "dbo.smoke_items_named", "dbo.smoke_items_table"], Names(functions));
            Assert.All(functions.EnumerateArray(), function => Assert.Equal(2, function.GetProperty("procedureType").GetInt32()));
        }

        [Fact]
        public async Task Stored_procedures_lists_the_sample_procedure()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/storedProcedures/{id}?database=smoke");

            var procedures = (await response.JsonAsync()).GetProperty("procedures");
            Assert.Equal(["dbo.smoke_noop"], Names(procedures));
            Assert.Equal(1, procedures[0].GetProperty("procedureType").GetInt32());
        }

        // msdb holds hundreds of tables and procedures SQL Server ships; none is the user's.
        [Fact]
        public async Task System_objects_are_left_out()
        {
            var tables = await (await GetAsync(id => $"/api/databaseSchema/tables/{id}?database=msdb")).JsonAsync();
            var procedures = await (await GetAsync(id => $"/api/databaseSchema/storedProcedures/{id}?database=msdb")).JsonAsync();

            Assert.Empty(tables.GetProperty("tables").EnumerateArray());
            Assert.Empty(procedures.GetProperty("procedures").EnumerateArray());
        }

        [Fact]
        public async Task Table_definition_has_columns_indexes_and_constraints()
        {
            var response = await GetAsync(id =>
                $"/api/databaseSchema/tableDefinition/{id}?database=smoke&schema=dbo&table=smoke_items");

            var definition = await response.JsonAsync();
            var columns = definition.GetProperty("columns");
            Assert.Equal(["id", "name", "note"], columns.Strings("columnName"));
            Assert.Equal("int", Column(columns, "id").GetProperty("dataType").GetString());
            Assert.Null(Length(Column(columns, "id")));
            Assert.Equal(50, Length(Column(columns, "name")));
            Assert.False(Column(columns, "name").GetProperty("isNullable").GetBoolean());
            Assert.Equal(-1, Length(Column(columns, "note")));
            Assert.True(Column(columns, "note").GetProperty("isNullable").GetBoolean());

            var indexes = definition.GetProperty("indexes").EnumerateArray().ToArray();
            Assert.Single(indexes);
            Assert.Equal(2, indexes[0].GetProperty("indexType").GetInt32());

            var constraints = definition.GetProperty("constraints").EnumerateArray().ToArray();
            Assert.Single(constraints);
            Assert.Equal("PRIMARY KEY", constraints[0].GetProperty("constraintType").GetString());
        }

        [Fact]
        public async Task Table_definition_names_types_as_SQL_Server_does()
        {
            var response = await GetAsync(id =>
                $"/api/databaseSchema/tableDefinition/{id}?database=smoke&schema=dbo&table=schema_types");

            var columns = (await response.JsonAsync()).GetProperty("columns").EnumerateArray()
                .Select(c => (c.GetProperty("columnName").GetString(), c.GetProperty("dataType").GetString(), Length(c), c.GetProperty("isNullable").GetBoolean()))
                .ToArray();

            (string?, string?, int?, bool)[] expected =
            [
                ("id", "int", null, false),
                ("name", "nvarchar", 20, true),
                ("code", "varchar", 10, false),
                ("body", "nvarchar", -1, true),
                ("bytes", "varbinary", -1, true),
                ("amount", "decimal(10,2)", null, true),
                ("made", "datetime2(3)", null, true),
                ("phone", "schema_phone", null, true),
                ("owner", "sysname", null, true),
                ("item_id", "int", null, true),
            ];
            Assert.Equal(expected, columns);
        }

        [Fact]
        public async Task Table_definition_has_every_index_and_constraint_kind()
        {
            var response = await GetAsync(id =>
                $"/api/databaseSchema/tableDefinition/{id}?database=smoke&schema=dbo&table=schema_types");

            var definition = await response.JsonAsync();
            var indexes = definition.GetProperty("indexes").EnumerateArray()
                .Select(i => (i.GetProperty("indexName").GetString(), i.GetProperty("isUnique").GetBoolean(), i.GetProperty("indexType").GetInt32()))
                .ToArray();
            (string?, bool, int)[] expectedIndexes =
            [
                ("PK_schema_types", true, 2),
                ("UQ_schema_types_code", true, 3),
                ("UX_schema_types_name", true, 1),
                ("IX_schema_types_made", false, 0),
            ];
            Assert.Equal(expectedIndexes, indexes);

            var constraints = definition.GetProperty("constraints").EnumerateArray()
                .Select(c => (c.GetProperty("constraintName").GetString(), c.GetProperty("constraintType").GetString()))
                .ToArray();
            (string?, string?)[] expectedConstraints =
            [
                ("PK_schema_types", "PRIMARY KEY"),
                ("UQ_schema_types_code", "UNIQUE"),
                ("FK_schema_types_item", "FOREIGN KEY"),
                ("CK_schema_types_amount", "CHECK"),
                ("DF_schema_types_code", "DEFAULT"),
            ];
            Assert.Equal(expectedConstraints, constraints);
        }

        [Fact]
        public async Task Table_definition_of_names_that_need_quoting()
        {
            var schema = Uri.EscapeDataString(SqlServerAppFixture.QuotedSchema);
            var table = Uri.EscapeDataString(SqlServerAppFixture.QuotedTable);

            var response = await GetAsync(id => $"/api/databaseSchema/tableDefinition/{id}?database=smoke&schema={schema}&table={table}");

            Assert.Equal(["Order Id", "Note"], (await response.JsonAsync()).GetProperty("columns").Strings("columnName"));
        }

        [Fact]
        public async Task Table_definition_of_a_missing_table_is_empty()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/tableDefinition/{id}?database=smoke&schema=dbo&table=no_such_table");

            var definition = await response.JsonAsync();
            Assert.Empty(definition.GetProperty("columns").EnumerateArray());
            Assert.Empty(definition.GetProperty("indexes").EnumerateArray());
            Assert.Empty(definition.GetProperty("constraints").EnumerateArray());
        }

        [Fact]
        public async Task A_database_the_login_cannot_open_is_a_database_error()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session,
                _fixture.ConnectBody(SqlServerAppFixture.LimitedUser, SqlServerAppFixture.LimitedPassword));

            var response = await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database=schema_closed")
                .ShouldBeAsync(HttpStatusCode.BadRequest);

            var message = await response.ErrorMessageAsync();
            Assert.Contains("Msg 4060, Level 11, State 1: Cannot open database \"schema_closed\" requested by the login. The login failed.", message);
            Assert.Contains("Msg 18456, Level 14, State 1: Login failed for user 'schema_limited'.", message);
        }
    }
}
