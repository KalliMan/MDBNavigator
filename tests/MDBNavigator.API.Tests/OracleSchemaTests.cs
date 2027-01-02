using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The tree's objects on Oracle. The sample objects come from OracleServerFixture. Written once, run against Oracle Free and XE.
    public abstract class OracleSchemaTests
    {
        private readonly OracleServerFixture _fixture;

        protected OracleSchemaTests(OracleServerFixture fixture) => _fixture = fixture;

        private object AsSystem => _fixture.ConnectBody("system");

        private object AsReader => _fixture.ConnectBody(OracleServerFixture.ReaderUser, OracleServerFixture.UserPassword);

        // A fresh user and connection per fact; returns the body of the GET.
        private async Task<JsonElement> GetAsync(Func<string, string> route, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, body);
            return await (await session.Client.GetAsync("/api/databaseSchema/" + route(connectionId)).ShouldBeAsync(expected)).JsonAsync();
        }

        private Task<JsonElement> DefinitionAsync(string table, string schema = "SMOKE")
            => GetAsync(id => $"tableDefinition/{id}?database={Uri.EscapeDataString(schema)}&schema={Uri.EscapeDataString(schema)}&table={Uri.EscapeDataString(table)}");

        private async Task<string[]> DatabaseNamesAsync(object? body = null)
            => (await GetAsync(id => $"databases/{id}", body)).GetProperty("databases").Strings("name").Select(name => name!).ToArray();

        private async Task<string[]> NamesAsync(string route, string list)
        {
            var objects = (await GetAsync(id => $"{route}/{id}?database=SMOKE")).GetProperty(list);
            Assert.All(objects.EnumerateArray(), o => Assert.Equal("SMOKE", o.GetProperty("databaseSchema").GetString()));
            return objects.Strings("name").Select(name => name!).ToArray();
        }

        [Fact]
        public async Task The_users_own_schema_comes_first_and_Oracles_own_and_empty_ones_are_left_out()
        {
            var names = await DatabaseNamesAsync();

            Assert.Equal("SMOKE", names[0]);
            Assert.DoesNotContain("SCHEMA_EMPTY", names);
            Assert.DoesNotContain("SYS", names);
        }

        // SYSTEM is one of Oracle's own: its own schema is listed, and no other of them.
        [Fact]
        public async Task SYSTEM_sees_itself_first_and_then_the_users_schemas()
        {
            var names = await DatabaseNamesAsync(AsSystem);

            Assert.Equal("SYSTEM", names[0]);
            Assert.Equal([OracleServerFixture.MixedCaseUser, "SMOKE"], names.Where(name => name is OracleServerFixture.MixedCaseUser or "SMOKE"));
            Assert.DoesNotContain("SYS", names);
            Assert.DoesNotContain("SCHEMA_EMPTY", names);
        }

        [Fact]
        public async Task A_schema_appears_when_the_user_may_see_something_in_it()
        {
            Assert.Equal(["SCHEMA_READER"], await DatabaseNamesAsync(AsReader));

            await _fixture.RunScriptAsync("grant select on smoke_items to schema_reader;");
            try
            {
                Assert.Equal(["SCHEMA_READER", "SMOKE"], await DatabaseNamesAsync(AsReader));
                var tables = await GetAsync(id => $"tables/{id}?database=SMOKE", AsReader);
                Assert.Equal(["SMOKE_ITEMS"], tables.GetProperty("tables").Strings("name"));
            }
            finally
            {
                await _fixture.RunScriptAsync("revoke select on smoke_items from schema_reader;");
            }
        }

        // Without the recycle bin, nested tables' storage, an index-organized table's overflow and a materialized view's own table.
        [Fact]
        public async Task Tables_are_those_a_user_made()
            => Assert.Equal(["Mixed Case", "SCHEMA_IOT", "SCHEMA_NESTED", "SCHEMA_TEMP", "SCHEMA_TYPES", "SMOKE_ITEMS"], await NamesAsync("tables", "tables"));

        [Fact]
        public async Task Views_include_materialized_views()
            => Assert.Equal(["SMOKE_ITEMS_MV", "SMOKE_ITEMS_VIEW"], await NamesAsync("views", "views"));

        // Also one with mistakes; none of a package.
        [Fact]
        public async Task Procedures_and_functions_are_those_outside_packages()
        {
            Assert.Equal(["SMOKE_BROKEN", "SMOKE_NOOP"], await NamesAsync("storedProcedures", "procedures"));
            Assert.Equal(["SMOKE_ADD"], await NamesAsync("functions", "procedures"));
        }

        [Fact]
        public async Task Packages_are_listed_also_without_a_body() => Assert.Equal(["SMOKE_PACK"], await NamesAsync("packages", "packages"));

        [Fact]
        public async Task Column_types_are_written_as_Oracle_writes_them()
        {
            var columns = (await DefinitionAsync("SCHEMA_TYPES")).GetProperty("columns");

            Assert.Equal(
                ["ID", "CODE", "BYTES", "WIDE", "FIXED", "ANY_NUMBER", "AMOUNT", "WHOLE", "APPROX", "DBL", "MADE", "MOMENT", "SPAN", "DOC", "RAW16", "XML", "LIST",
                    "UPPER_CODE", "ITEM_ID", "NN", "HIDDEN"],
                columns.Strings("columnName"));
            Assert.Equal(
                ["NUMBER(10)", "VARCHAR2(20 CHAR)", "VARCHAR2(30 BYTE)", "NVARCHAR2(10)", "CHAR(3 BYTE)", "NUMBER", "NUMBER(10,2)", "NUMBER(*,0)", "FLOAT(126)",
                    "BINARY_DOUBLE", "DATE", "TIMESTAMP(9) WITH TIME ZONE", "INTERVAL DAY(3) TO SECOND(4)", "CLOB", "RAW(16)", "XMLTYPE", "SMOKE.SMOKE_LIST",
                    "VARCHAR2(20 CHAR)", "NUMBER(10)", "NUMBER", "NUMBER"],
                columns.Strings("dataType"));
            Assert.All(columns.EnumerateArray(), column => Assert.Equal(JsonValueKind.Null, column.GetProperty("maxLength").ValueKind));
            var nullable = columns.EnumerateArray().Where(column => !column.GetProperty("isNullable").GetBoolean()).Select(column => column.GetProperty("columnName").GetString());
            Assert.Equal(["ID", "CODE", "NN"], nullable);
        }

        // The check that Oracle makes for each NOT NULL isn't listed, also not a named one.
        [Fact]
        public async Task Constraints_and_indexes_leave_out_what_the_columns_say()
        {
            var definition = await DefinitionAsync("SCHEMA_TYPES");

            var constraints = definition.GetProperty("constraints").EnumerateArray()
                .Select(constraint => (Name: constraint.GetProperty("constraintName").GetString()!, Type: constraint.GetProperty("constraintType").GetString()!))
                .ToArray();
            Assert.Equal(["PRIMARY KEY", "UNIQUE", "UNIQUE", "FOREIGN KEY", "CHECK"], constraints.Select(constraint => constraint.Type));
            // Oracle's own for the nested table, then ours.
            Assert.Equal(["UQ_CODE", "FK_ITEM", "CK_AMOUNT"], constraints.Skip(2).Select(constraint => constraint.Name));

            var indexes = definition.GetProperty("indexes").EnumerateArray().ToArray();
            Assert.Equal([2, 3, 3, 1, 0], indexes.Select(index => index.GetProperty("indexType").GetInt32()));
            Assert.Equal(["UX_WIDE", "IX_LOWER"], indexes.Skip(3).Select(index => index.GetProperty("indexName").GetString()));
            Assert.Equal([true, true, true, true, false], indexes.Select(index => index.GetProperty("isUnique").GetBoolean()));
        }

        [Fact]
        public async Task Names_keep_their_case_and_their_letters()
        {
            var columns = (await DefinitionAsync("Mixed Case")).GetProperty("columns");

            Assert.Equal(["Order Id", "Größe"], columns.Strings("columnName"));
        }

        [Fact]
        public async Task A_name_that_is_no_table_has_an_empty_definition()
        {
            var definition = await DefinitionAsync("NOSUCH");

            Assert.Empty(definition.GetProperty("columns").EnumerateArray());
            Assert.Empty(definition.GetProperty("indexes").EnumerateArray());
            Assert.Empty(definition.GetProperty("constraints").EnumerateArray());
        }

        // A name in lower case is another name.
        [Theory]
        [InlineData("NOPE")]
        [InlineData("smoke")]
        public async Task A_schema_that_is_not_there_is_said_so(string schema)
        {
            var error = await GetAsync(id => $"tables/{id}?database={schema}", expected: HttpStatusCode.BadRequest);

            Assert.Contains($"There is no schema \"{schema}\".", error.ToString().Replace("\\u0022", "\""));
        }

        // A connection from the pool still has the schema of its last user, so it is set every time.
        [Fact]
        public async Task A_schema_does_not_stay_with_a_connection_in_the_pool()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, AsSystem);

            var tables = await (await session.Client.GetAsync($"/api/databaseSchema/tables/{connectionId}?database={Uri.EscapeDataString(OracleServerFixture.MixedCaseUser)}")
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal(["T"], tables.GetProperty("tables").Strings("name"));

            var databases = await (await session.Client.GetAsync($"/api/databaseSchema/databases/{connectionId}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal("SYSTEM", databases.GetProperty("databases").Strings("name").First());
            var reconnected = await (await session.Client.PostAsJsonAsync($"/api/databaseConnection/reconnect/{connectionId}", AsSystem)
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
            Assert.Equal("SYSTEM", reconnected.GetProperty("openDatabaseName").GetString());
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleSchemaTestsOnFree : OracleSchemaTests
    {
        public OracleSchemaTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleSchemaTestsOnXe : OracleSchemaTests
    {
        public OracleSchemaTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
