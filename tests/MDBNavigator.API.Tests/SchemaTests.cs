using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The sample objects come from AppFixture's SampleSchema.
    [Collection(ApiCollection.Name)]
    public class SchemaTests
    {
        private readonly AppFixture _fixture;

        public SchemaTests(AppFixture fixture) => _fixture = fixture;

        // A fresh user and connection per fact; returns the successful response of the GET.
        private async Task<HttpResponseMessage> GetAsync(Func<string, string> route)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            return await session.Client.GetAsync(route(connectionId)).ShouldBeAsync(HttpStatusCode.OK);
        }

        [Fact]
        public async Task Databases_lists_the_database()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/databases/{id}");

            var databases = (await response.JsonAsync()).GetProperty("databases");
            Assert.Contains("postgres", databases.Strings("name"));
        }

        // A database the user can't connect to is left out (the tree could only show an error for it); a superuser
        // still sees it. The role, the database and the role's sessions are removed whatever happens.
        [Fact]
        public async Task Databases_lists_only_those_the_user_may_connect_to()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var superuser = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            try
            {
                var setup = await session.RunAsync(superuser,
                    """
                    create role schema_limited login password 'schema-limited-password';
                    create database schema_closed;
                    revoke connect on database schema_closed from public;
                    """, hub);
                Assert.Equal("Completed", setup.Finished.GetProperty("status").GetString());

                var connect = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", new
                {
                    serverType = "PostgreSQL",
                    serverName = _fixture.PgHost,
                    port = _fixture.PgPort,
                    userName = "schema_limited",
                    password = "schema-limited-password",
                    databaseName = AppFixture.Database
                }).ShouldBeAsync(HttpStatusCode.OK);
                var limited = (await connect.JsonAsync()).GetProperty("connectionId").GetString();

                var forLimited = await session.Client.GetAsync($"/api/databaseSchema/databases/{limited}").ShouldBeAsync(HttpStatusCode.OK);
                var names = (await forLimited.JsonAsync()).GetProperty("databases").Strings("name");
                Assert.Contains("postgres", names);
                Assert.DoesNotContain("schema_closed", names);

                var forSuperuser = await session.Client.GetAsync($"/api/databaseSchema/databases/{superuser}").ShouldBeAsync(HttpStatusCode.OK);
                Assert.Contains("schema_closed", (await forSuperuser.JsonAsync()).GetProperty("databases").Strings("name"));
            }
            finally
            {
                // The app keeps the limited connection open; a role with a session can't always be dropped cleanly.
                await session.RunAsync(superuser,
                    """
                    select pg_terminate_backend(pid) from pg_stat_activity where usename = 'schema_limited';
                    drop database if exists schema_closed with (force);
                    drop role if exists schema_limited;
                    """, hub);
            }
        }

        [Fact]
        public async Task Tables_lists_the_sample_table()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/tables/{id}?database=postgres");

            var tables = (await response.JsonAsync()).GetProperty("tables");
            Assert.Contains(tables.EnumerateArray(), table =>
                table.GetProperty("databaseSchema").GetString() == "public" && table.GetProperty("name").GetString() == "smoke_items");
        }

        [Fact]
        public async Task Table_definition_has_columns_and_indexes()
        {
            var response = await GetAsync(id =>
                $"/api/databaseSchema/tableDefinition/{id}?database=postgres&schema=public&table=smoke_items");

            var definition = await response.JsonAsync();
            var columns = definition.GetProperty("columns");
            Assert.Equal(["id", "name", "note"], columns.Strings("columnName"));
            Assert.False(Column(columns, "name").GetProperty("isNullable").GetBoolean());
            Assert.True(Column(columns, "note").GetProperty("isNullable").GetBoolean());
            Assert.NotEmpty(definition.GetProperty("indexes").EnumerateArray());
        }

        // Like DiagramTests: these two create their own schema_ objects through the execute endpoint and drop them again,
        // so the other tests' objects are never touched.
        private async Task<JsonElement> WithObjectsAsync(string createScript, string dropScript, Func<string, string> route)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            try
            {
                var create = await session.RunAsync(connectionId, createScript, hub);
                Assert.Equal("Completed", create.Finished.GetProperty("status").GetString());

                var response = await session.Client.GetAsync(route(connectionId)).ShouldBeAsync(HttpStatusCode.OK);
                return await response.JsonAsync();
            }
            finally
            {
                await session.RunAsync(connectionId, dropScript, hub);
            }
        }

        // information_schema says only USER-DEFINED and ARRAY for these, and a domain's base type.
        [Fact]
        public async Task Table_definition_names_enum_array_and_domain_types()
        {
            var definition = await WithObjectsAsync(
                """
                create type schema_mood as enum ('ok', 'sad');
                create domain schema_year as int check (value > 1900);
                create table schema_types (id int primary key, mood schema_mood, tags text[], made schema_year, name varchar(20));
                """,
                "drop table if exists schema_types; drop domain if exists schema_year; drop type if exists schema_mood;",
                id => $"/api/databaseSchema/tableDefinition/{id}?database=postgres&schema=public&table=schema_types");

            var columns = definition.GetProperty("columns");
            Assert.Equal(["id", "mood", "tags", "made", "name"], columns.Strings("columnName"));
            Assert.Equal(["integer", "schema_mood", "text[]", "schema_year", "character varying"], columns.Strings("dataType"));
            Assert.Equal(20, Column(columns, "name").GetProperty("maxLength").GetInt32());
        }

        // Partitions stay in the list, marked, also one that is itself partitioned. A table that only inherits is none.
        [Fact]
        public async Task Tables_says_which_ones_are_partitions()
        {
            var answer = await WithObjectsAsync(
                """
                create table schema_part (id int, made date) partition by range (made);
                create table schema_part_a partition of schema_part for values from ('2020-01-01') to ('2021-01-01');
                create table schema_part_b partition of schema_part default partition by list (id);
                create table schema_part_b_1 partition of schema_part_b default;
                create table schema_plain (id int);
                create table schema_plain_child () inherits (schema_plain);
                """,
                "drop table if exists schema_part, schema_plain cascade;",
                id => $"/api/databaseSchema/tables/{id}?database=postgres");

            Assert.Equal(
                ["schema_part: False", "schema_part_a: True", "schema_part_b: True", "schema_part_b_1: True",
                    "schema_plain: False", "schema_plain_child: False"],
                answer.GetProperty("tables").EnumerateArray()
                    .Select(table => $"{table.GetProperty("name").GetString()}: {table.GetProperty("isPartition").GetBoolean()}")
                    .Where(text => text.StartsWith("schema_p")));
        }

        [Fact]
        public async Task Tables_and_views_come_sorted_by_name()
        {
            // Created in the opposite order: without a sort PostgreSQL tends to list them as created.
            const string create = """
                create table schema_sort_b (id int);
                create table schema_sort_a (id int);
                create view schema_sort_view_b as select 1 as x;
                create view schema_sort_view_a as select 1 as x;
                """;
            const string drop = "drop view if exists schema_sort_view_a, schema_sort_view_b; drop table if exists schema_sort_a, schema_sort_b;";

            var tables = (await WithObjectsAsync(create, drop, id => $"/api/databaseSchema/tables/{id}?database=postgres"))
                .GetProperty("tables").Strings("name").ToList();
            Assert.True(tables.IndexOf("schema_sort_a") >= 0 && tables.IndexOf("schema_sort_a") < tables.IndexOf("schema_sort_b"),
                string.Join(", ", tables));
            Assert.True(tables.IndexOf("schema_sort_b") < tables.IndexOf("smoke_items"), string.Join(", ", tables));

            var views = (await WithObjectsAsync(create, drop, id => $"/api/databaseSchema/views/{id}?database=postgres"))
                .GetProperty("views").Strings("name").ToList();
            Assert.True(views.IndexOf("schema_sort_view_a") >= 0 && views.IndexOf("schema_sort_view_a") < views.IndexOf("schema_sort_view_b"),
                string.Join(", ", views));
        }

        [Fact]
        public async Task Views_lists_the_sample_view()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/views/{id}?database=postgres");

            Assert.Contains("smoke_items_view", await response.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task Functions_lists_the_sample_function()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/functions/{id}?database=postgres");

            Assert.Contains("smoke_add", await response.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task Stored_procedures_lists_the_sample_procedure()
        {
            var response = await GetAsync(id => $"/api/databaseSchema/storedProcedures/{id}?database=postgres");

            Assert.Contains("smoke_noop", await response.Content.ReadAsStringAsync());
        }

        private static JsonElement Column(JsonElement columns, string name)
            => columns.EnumerateArray().Single(column => column.GetProperty("columnName").GetString() == name);
    }
}
