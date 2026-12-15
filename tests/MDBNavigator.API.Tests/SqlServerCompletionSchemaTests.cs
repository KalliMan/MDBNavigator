using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // SQL Server's side of CompletionSchemaTests. The sample objects come from SqlServerAppFixture's SampleSchema.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerCompletionSchemaTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerCompletionSchemaTests(SqlServerAppFixture fixture) => _fixture = fixture;

        private async Task<JsonElement> GetCompletionAsync(object? connectBody = null, string database = SqlServerAppFixture.Database)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, connectBody);
            var response = await session.Client.GetAsync($"/api/databaseSchema/completion/{connectionId}?database={database}").ShouldBeAsync(HttpStatusCode.OK);
            return await response.JsonAsync();
        }

        private static List<string?> Texts(JsonElement completion, string list)
            => completion.GetProperty(list).EnumerateArray().Select(item => item.GetString()).ToList();

        private static JsonElement Relation(JsonElement completion, string schema, string name)
            => completion.GetProperty("relations").EnumerateArray().Single(relation =>
                relation.GetProperty("schema").GetString() == schema && relation.GetProperty("name").GetString() == name);

        [Fact]
        public async Task Completion_lists_a_table_with_its_columns_in_order_and_their_types()
        {
            var completion = await GetCompletionAsync();

            var table = Relation(completion, "dbo", "schema_types");
            Assert.Equal("table", table.GetProperty("kind").GetString());
            var columns = table.GetProperty("columns");
            Assert.Equal(["id", "name", "code", "body", "bytes", "amount", "made", "phone", "owner", "item_id"], columns.Strings("name"));
            Assert.Equal(
                ["int", "nvarchar(20)", "varchar(10)", "nvarchar(max)", "varbinary(max)", "decimal(10,2)", "datetime2(3)", "schema_phone", "sysname", "int"],
                columns.Strings("dataType"));
        }

        [Fact]
        public async Task Completion_lists_a_view_as_a_view()
        {
            var completion = await GetCompletionAsync();

            var view = Relation(completion, "dbo", "smoke_items_view");
            Assert.Equal("view", view.GetProperty("kind").GetString());
            Assert.Equal(["id", "name"], view.GetProperty("columns").Strings("name"));
        }

        [Fact]
        public async Task Completion_keeps_names_with_quotes_and_capitals_as_they_are()
        {
            var completion = await GetCompletionAsync();

            Assert.Contains(SqlServerAppFixture.QuotedSchema, Texts(completion, "schemas"));
            var table = Relation(completion, SqlServerAppFixture.QuotedSchema, SqlServerAppFixture.QuotedTable);
            Assert.Equal(["Order Id", "Note"], table.GetProperty("columns").Strings("name"));
        }

        [Fact]
        public async Task Completion_lists_every_kind_of_function_and_the_procedures()
        {
            var completion = await GetCompletionAsync();

            var functions = completion.GetProperty("functions").EnumerateArray()
                .ToDictionary(function => function.GetProperty("name").GetString()!, function => function.GetProperty("kind").GetString());
            Assert.Equal("function", functions["smoke_add"]);
            Assert.Equal("function", functions["smoke_items_named"]);
            Assert.Equal("function", functions["smoke_items_table"]);
            Assert.Equal("procedure", functions["smoke_noop"]);
        }

        [Fact]
        public async Task Completion_has_dbo_as_the_search_path_and_leaves_built_in_schemas_out()
        {
            var completion = await GetCompletionAsync();

            Assert.Equal(["dbo"], Texts(completion, "searchPath"));
            Assert.Empty(Texts(completion, "schemas").Intersect(["sys", "INFORMATION_SCHEMA", "guest", "db_owner", "db_datareader"]));
            Assert.False(completion.GetProperty("truncated").GetBoolean());
            Assert.False(completion.GetProperty("caseSensitive").GetBoolean());
        }

        // A login sees the names it has a permission on, and its own default schema comes before dbo. One test for both: it
        // makes a login of its own, so the fixture's objects stay as they are for the other tests.
        [Fact]
        public async Task A_login_sees_its_own_tables_and_its_default_schema_first()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var admin = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            const string password = "Names-only-28";
            try
            {
                var made = await SqlServerAppFixture.RunAsync(session, admin, $"""
                    create schema completion_own;
                    go
                    create table completion_own.mine (id int, phone dbo.schema_phone);
                    create login completion_login with password = N'{password}', default_database = smoke;
                    create user completion_login for login completion_login with default_schema = completion_own;
                    grant select on completion_own.mine to completion_login;
                    """, hub);
                Assert.Equal("Completed", made.Finished.GetProperty("status").GetString());

                var completion = await GetCompletionAsync(_fixture.ConnectBody("completion_login", password));

                Assert.Equal(["completion_own", "dbo"], Texts(completion, "searchPath"));
                Assert.Equal(["mine"], completion.GetProperty("relations").Strings("name"));
                // Without a permission on the type it made, its base type is all the catalog shows.
                Assert.Equal(["int", "nvarchar(25)"], Relation(completion, "completion_own", "mine").GetProperty("columns").Strings("dataType"));
            }
            finally
            {
                // The login's pooled connections would keep it from being dropped.
                await SqlServerAppFixture.RunAsync(session, admin, """
                    declare @kill nvarchar(max) = N'';
                    select @kill += N'kill ' + cast(session_id as nvarchar(10)) + N';' from sys.dm_exec_sessions where login_name = N'completion_login';
                    exec (@kill);
                    go
                    drop table if exists completion_own.mine;
                    drop user if exists completion_login;
                    drop schema if exists completion_own;
                    drop login completion_login;
                    """, hub);
            }
        }

        // The editor offers the names in this order, so Enter after "film" must not take archive.film; and a cap cuts the
        // schemas at the end. In a database of its own, case-sensitive, where the first login has a default schema and the
        // second one's doesn't exist (SCHEMA_NAME() is null).
        [Fact]
        public async Task The_search_paths_schemas_come_first()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var admin = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();
            const string password = "Names-only-28";
            try
            {
                var made = await SqlServerAppFixture.RunAsync(session, admin, $"""
                    create database completion_order collate Latin1_General_CS_AS;
                    go
                    use completion_order;
                    go
                    create schema archive;
                    go
                    create schema sales;
                    go
                    create table archive.film (id int);
                    create table dbo.film (id int);
                    create table sales.film (id int);
                    go
                    create procedure archive.recount as select 1;
                    go
                    create procedure dbo.recount as select 1;
                    go
                    create procedure sales.recount as select 1;
                    go
                    create synonym sales.elsewhere for archive.film;
                    go
                    create login completion_sales with password = N'{password}';
                    create login completion_nowhere with password = N'{password}';
                    create user completion_sales for login completion_sales with default_schema = sales;
                    create user completion_nowhere for login completion_nowhere with default_schema = nowhere;
                    grant select, execute to completion_sales, completion_nowhere;
                    """, hub);
                Assert.Equal("Completed", made.Finished.GetProperty("status").GetString());

                foreach (var (login, searchPath, order) in new (string, string[], string[])[]
                {
                    ("completion_sales", ["sales", "dbo"], ["sales", "dbo", "archive"]),
                    ("completion_nowhere", ["dbo"], ["dbo", "archive", "sales"]),
                })
                {
                    var completion = await GetCompletionAsync(_fixture.ConnectBody(login, password, "completion_order"), "completion_order");

                    Assert.Equal(searchPath, Texts(completion, "searchPath"));
                    Assert.Equal(order, completion.GetProperty("relations").Strings("schema"));
                    var functions = completion.GetProperty("functions").EnumerateArray().ToLookup(function => function.GetProperty("kind").GetString());
                    Assert.Equal(order, functions["procedure"].Select(procedure => procedure.GetProperty("schema").GetString()));
                    // A plain name can mean a synonym, so the editor has to know them.
                    var synonym = Assert.Single(functions["synonym"]);
                    Assert.Equal("sales.elsewhere", $"{synonym.GetProperty("schema").GetString()}.{synonym.GetProperty("name").GetString()}");
                    Assert.True(completion.GetProperty("caseSensitive").GetBoolean());
                }
            }
            finally
            {
                // The logins' pooled connections would keep them and the database from being dropped.
                await SqlServerAppFixture.RunAsync(session, admin, """
                    use master;
                    if db_id(N'completion_order') is not null alter database completion_order set single_user with rollback immediate;
                    drop database if exists completion_order;
                    go
                    declare @kill nvarchar(max) = N'';
                    select @kill += N'kill ' + cast(session_id as nvarchar(10)) + N';' from sys.dm_exec_sessions where login_name in (N'completion_sales', N'completion_nowhere');
                    exec (@kill);
                    go
                    drop login completion_sales;
                    drop login completion_nowhere;
                    """, hub);
            }
        }

        [Fact]
        public async Task Completion_for_an_unknown_connection_is_a_bad_request()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            await session.Client.GetAsync($"/api/databaseSchema/completion/{Guid.NewGuid()}?database=smoke").ShouldBeAsync(HttpStatusCode.BadRequest);
        }
    }
}
