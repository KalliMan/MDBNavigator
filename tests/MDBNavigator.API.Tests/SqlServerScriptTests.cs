using MDBNavigator.API.Tests.Infrastructure;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // The script endpoints on MS SQL Server; mirrors ScriptTests and ScriptQuotingTests, against the fixture's objects.
    // That the scripts make the same objects again is SqlServerScriptRoundTripTests.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerScriptTests
    {
        private const string QuotedTable = "[Smoke \"Quoted]]].[Mixed Case]";
        private static readonly string QuotedTableQuery =
            $"schema={Uri.EscapeDataString(SqlServerAppFixture.QuotedSchema)}&table={Uri.EscapeDataString(SqlServerAppFixture.QuotedTable)}";

        private readonly SqlServerAppFixture _fixture;

        public SqlServerScriptTests(SqlServerAppFixture fixture) => _fixture = fixture;

        private async Task<string> ScriptAsync(string route, string query, HttpStatusCode expected = HttpStatusCode.OK)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);

            var response = await session.Client.GetAsync($"/api/databaseCommand/{route}/{connectionId}?database={SqlServerAppFixture.Database}&{query}")
                .ShouldBeAsync(expected);

            return await response.Content.ReadAsStringAsync();
        }

        [Theory]
        [InlineData("tableRecordsScript", "schema=dbo&table=smoke_items&recordsNumber=100", "SELECT TOP (100) * FROM [dbo].[smoke_items]")]
        [InlineData("tableRecordsScript", "schema=dbo&table=smoke_items&recordsNumber=-1", "SELECT * FROM [dbo].[smoke_items]")]
        [InlineData("createNewTableScript", "schema=dbo",
            "CREATE TABLE [dbo].[MyTable]\n(\n    [Id] int IDENTITY(1,1) NOT NULL,\n    CONSTRAINT [PK_MyTable] PRIMARY KEY ([Id])\n);")]
        [InlineData("createTableScript", "schema=dbo&table=smoke_items",
            "CREATE TABLE [dbo].[smoke_items]\n(\n    [id] int NOT NULL,\n    [name] nvarchar(50) NOT NULL,\n    [note] nvarchar(max) NULL,\n    PRIMARY KEY CLUSTERED ([id])\n);")]
        [InlineData("dropTableScript", "schema=dbo&table=smoke_items", "DROP TABLE [dbo].[smoke_items];")]
        [InlineData("insertTableScript", "schema=dbo&table=smoke_items", "INSERT INTO [dbo].[smoke_items] ([id], [name], [note])\nVALUES (DEFAULT, DEFAULT, DEFAULT);")]
        [InlineData("procedureDefinition", "schema=dbo&name=smoke_noop", "CREATE OR ALTER PROCEDURE dbo.smoke_noop AS SELECT 1;\nGO\n")]
        [InlineData("procedureDefinition", "schema=dbo&name=smoke_add", "CREATE OR ALTER FUNCTION dbo.smoke_add(@a int, @b int) RETURNS int AS BEGIN RETURN @a + @b; END;\nGO\n")]
        [InlineData("dropProcedureScript", "schema=dbo&name=smoke_noop", "DROP PROCEDURE [dbo].[smoke_noop];")]
        [InlineData("dropProcedureScript", "schema=dbo&name=smoke_add", "DROP FUNCTION [dbo].[smoke_add];")]
        [InlineData("dropProcedureScript", "schema=dbo&name=smoke_items_named", "DROP FUNCTION [dbo].[smoke_items_named];")]
        [InlineData("viewDefinition", "schema=dbo&name=smoke_items_view", "CREATE OR ALTER VIEW dbo.smoke_items_view AS SELECT id, name FROM dbo.smoke_items;\nGO\n")]
        [InlineData("dropViewScript", "schema=dbo&name=smoke_items_view", "DROP VIEW [dbo].[smoke_items_view];")]
        public async Task Script_endpoints_return_T_SQL(string route, string query, string expected)
        {
            Assert.Equal(expected, await ScriptAsync(route, query));
        }

        [Theory]
        [InlineData("createStoredProcedureScript", "CREATE OR ALTER PROCEDURE [dbo].[MyProcName]")]
        [InlineData("createFunctionScript", "CREATE OR ALTER FUNCTION [dbo].[MyFuncName]")]
        [InlineData("createViewScript", "CREATE OR ALTER VIEW [dbo].[MyView]")]
        public async Task Module_templates_are_T_SQL(string route, string expected)
        {
            Assert.StartsWith(expected, await ScriptAsync(route, "schema=dbo"));
        }

        [Theory]
        [InlineData("dropTableScript", "", $"DROP TABLE {QuotedTable};")]
        [InlineData("tableRecordsScript", "&recordsNumber=5", $"SELECT TOP (5) * FROM {QuotedTable}")]
        [InlineData("insertTableScript", "", $"INSERT INTO {QuotedTable} ([Order Id], [Note])\nVALUES (DEFAULT, DEFAULT);")]
        [InlineData("createTableScript", "",
            $"CREATE TABLE {QuotedTable}\n(\n    [Order Id] int NOT NULL,\n    [Note] nvarchar(max) NULL,\n    PRIMARY KEY CLUSTERED ([Order Id])\n);")]
        public async Task Names_are_quoted(string route, string query, string expected)
        {
            Assert.Equal(expected, await ScriptAsync(route, QuotedTableQuery + query));
        }

        [Theory]
        [InlineData("createTableScript", "schema=dbo&table=no_such_table")]
        [InlineData("createTableScript", "schema=dbo&table=smoke_items_view")]
        [InlineData("insertTableScript", "schema=dbo&table=no_such_table")]
        [InlineData("procedureDefinition", "schema=dbo&name=no_such_routine")]
        [InlineData("procedureDefinition", "schema=dbo&name=smoke_items_view")]
        [InlineData("dropProcedureScript", "schema=dbo&name=no_such_routine")]
        [InlineData("viewDefinition", "schema=dbo&name=no_such_view")]
        public async Task An_object_that_does_not_exist_answers_404(string route, string query)
        {
            await ScriptAsync(route, query, HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task An_invalid_identifier_answers_400()
        {
            await ScriptAsync("dropTableScript", "schema=%20&table=t", HttpStatusCode.BadRequest);
        }
    }
}
