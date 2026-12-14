using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Testcontainers.MsSql;

namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class SqlServerCollection : ICollectionFixture<SqlServerAppFixture>
    {
        public const string Name = "API with SQL Server";
    }

    // One SQL Server container for every SQL Server test: it takes about 2 GB and up to a minute to start (spec decision 17).
    // The app comes from an AppFixture of its own, used as it is (its start isn't virtual, and the PostgreSQL tests'
    // fixtures stay unchanged); that also brings a PostgreSQL container, so a test can open both server types side by side.
    // Tests that depend on state use a fresh account (App.NewUserAsync), so they don't need to run in any order.
    public sealed class SqlServerAppFixture : IAsyncLifetime
    {
        public const string Database = "smoke";
        public const string SaUser = "sa";
        public const string SaPassword = "Smoke-sa-password-1";
        public const string LimitedUser = "schema_limited";
        public const string LimitedPassword = "Schema-limited-1";
        public const string ClosedDatabase = "schema_closed";
        public const string OfflineDatabase = "schema_offline";
        public const string QuotedSchema = "Smoke \"Quoted]";
        public const string QuotedTable = "Mixed Case";

        // Read-only for the tests: nobody changes these objects. Run by sqlcmd in the container, in the database "smoke".
        // QUOTED_IDENTIFIER first: Testcontainers runs sqlcmd without -I, so it is OFF, and the filtered index would fail.
        private const string SampleSchema = """
            SET QUOTED_IDENTIFIER ON;
            CREATE TABLE dbo.smoke_items (id int NOT NULL PRIMARY KEY, name nvarchar(50) NOT NULL, note nvarchar(max) NULL);
            INSERT INTO dbo.smoke_items VALUES (1, N'one', NULL), (2, N'two', N'x');
            GO
            CREATE VIEW dbo.smoke_items_view AS SELECT id, name FROM dbo.smoke_items;
            GO
            CREATE FUNCTION dbo.smoke_add(@a int, @b int) RETURNS int AS BEGIN RETURN @a + @b; END;
            GO
            CREATE FUNCTION dbo.smoke_items_named(@name nvarchar(50)) RETURNS TABLE AS RETURN SELECT id FROM dbo.smoke_items WHERE name = @name;
            GO
            CREATE FUNCTION dbo.smoke_items_table() RETURNS @items TABLE (id int) AS BEGIN INSERT INTO @items SELECT id FROM dbo.smoke_items; RETURN; END;
            GO
            CREATE PROCEDURE dbo.smoke_noop AS SELECT 1;
            GO
            CREATE SCHEMA [Smoke "Quoted]]];
            GO
            CREATE TABLE [Smoke "Quoted]]].[Mixed Case] ([Order Id] int NOT NULL PRIMARY KEY, [Note] nvarchar(max) NULL);
            GO
            CREATE TYPE dbo.schema_phone FROM nvarchar(25) NULL;
            GO
            CREATE TABLE dbo.schema_types (
                id int NOT NULL CONSTRAINT PK_schema_types PRIMARY KEY,
                name nvarchar(20) NULL,
                code varchar(10) NOT NULL CONSTRAINT DF_schema_types_code DEFAULT ('x'),
                body nvarchar(max) NULL,
                bytes varbinary(max) NULL,
                amount decimal(10, 2) NULL CONSTRAINT CK_schema_types_amount CHECK (amount >= 0),
                made datetime2(3) NULL,
                phone dbo.schema_phone NULL,
                owner sysname NULL,
                item_id int NULL CONSTRAINT FK_schema_types_item REFERENCES dbo.smoke_items (id),
                CONSTRAINT UQ_schema_types_code UNIQUE (code)
            );
            CREATE UNIQUE INDEX UX_schema_types_name ON dbo.schema_types (name) WHERE name IS NOT NULL;
            CREATE INDEX IX_schema_types_made ON dbo.schema_types (made);
            GO
            CREATE TABLE dbo.schema_sort_b (id int);
            CREATE TABLE dbo.schema_sort_a (id int);
            GO
            CREATE VIEW dbo.schema_sort_view_b AS SELECT 1 AS x;
            GO
            CREATE VIEW dbo.schema_sort_view_a AS SELECT 1 AS x;
            GO
            CREATE LOGIN schema_limited WITH PASSWORD = N'Schema-limited-1', DEFAULT_DATABASE = smoke;
            CREATE USER schema_limited FOR LOGIN schema_limited;
            CREATE DATABASE schema_closed;
            CREATE DATABASE schema_offline;
            GO
            ALTER DATABASE schema_offline SET OFFLINE;
            GO
            """;

        private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .WithPassword(SaPassword)
            .WithDatabase(Database)
            .Build();

        public AppFixture App { get; } = new();
        public string Host { get; private set; } = "";
        public int Port { get; private set; }

        public async Task InitializeAsync()
        {
            await Task.WhenAll(_container.StartAsync(), App.InitializeAsync());
            Host = _container.Hostname;
            Port = _container.GetMappedPublicPort(MsSqlBuilder.MsSqlPort);

            var schema = await _container.ExecScriptAsync(SampleSchema);
            if (schema.ExitCode != 0)
            {
                throw new InvalidOperationException($"The sample schema failed (exit code {schema.ExitCode}): {schema.Stdout}{schema.Stderr}");
            }
        }

        public async Task DisposeAsync()
        {
            await App.DisposeAsync();
            await _container.DisposeAsync();
        }

        public object ConnectBody(string userName = SaUser, string? password = SaPassword, string? databaseName = Database, Guid? savedConnectionId = null) => new
        {
            serverType = "MS SQL Server",
            serverName = Host,
            port = Port,
            userName,
            password,
            databaseName,
            savedConnectionId
        };

        // ApiSession.ConnectAsync connects to PostgreSQL; this is its SQL Server twin. Returns the connection id.
        public async Task<string> ConnectAsync(ApiSession session, object? body = null)
        {
            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", body ?? ConnectBody());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var connectionId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("connectionId").GetString();
            Assert.False(string.IsNullOrEmpty(connectionId));
            return connectionId;
        }
    }
}
