using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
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
    // A second app, Limits, has the run limits of LimitsAppFixture and connects to the same SQL Server: the limits tests
    // need other settings, not another SQL Server (its PostgreSQL container is the price, about 100 MB and a few seconds).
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
        public const string ContainedDatabase = "schema_contained";
        public const string ContainedUser = "schema_contained_user";
        public const string ContainedPassword = "Schema-contained-1";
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
            EXEC sp_configure 'contained database authentication', 1;
            RECONFIGURE;
            GO
            CREATE DATABASE schema_contained CONTAINMENT = PARTIAL;
            GO
            USE schema_contained;
            GO
            CREATE USER schema_contained_user WITH PASSWORD = N'Schema-contained-1';
            GO
            """;

        private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .WithPassword(SaPassword)
            .WithDatabase(Database)
            .Build();

        private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(30);

        public AppFixture App { get; } = new();
        public LimitsAppFixture Limits { get; } = new();
        // A third app, with the demo on and this SQL Server as its second sample.
        public DemoSqlServerAppFixture Demo { get; private set; } = null!;
        public string Host { get; private set; } = "";
        public int Port { get; private set; }

        public async Task InitializeAsync()
        {
            await Task.WhenAll(_container.StartAsync(), App.InitializeAsync(), Limits.InitializeAsync());
            Host = _container.Hostname;
            Port = _container.GetMappedPublicPort(MsSqlBuilder.MsSqlPort);
            // Its settings name the SQL Server, so only now.
            Demo = new DemoSqlServerAppFixture(Host, Port);
            await Demo.InitializeAsync();

            var schema = await _container.ExecScriptAsync(SampleSchema);
            if (schema.ExitCode != 0)
            {
                throw new InvalidOperationException($"The sample schema failed (exit code {schema.ExitCode}): {schema.Stdout}{schema.Stderr}");
            }
        }

        // Freezes the whole SQL Server, to make it not answer: a test that does must unpause it in a finally. Tests of this
        // collection run one after another, and nothing else uses this container, so no other test can be caught by it.
        public Task PauseAsync() => _container.PauseAsync();

        public Task UnpauseAsync() => _container.UnpauseAsync();

        public async Task DisposeAsync()
        {
            if (Demo is not null)
            {
                await Demo.DisposeAsync();
            }
            await Limits.DisposeAsync();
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

        // ApiSession.PostExecuteAsync and RunAsync run in PostgreSQL's database; these are their SQL Server twins, in
        // "smoke" unless the test names another database. plan: "Estimate" or "Analyze" asks for the batch's plan.
        public static Task<HttpResponseMessage> PostExecuteAsync(ApiSession session, string connectionId, string sql, string executionId, string database = Database, string plan = "None")
            => session.Client.PostAsJsonAsync("/api/databaseCommand", new
            {
                connectionId,
                databaseName = database,
                cmdQuery = sql,
                executionId,
                plan
            });

        // The hubs known to receive the run's messages (EnsureListeningAsync).
        private static readonly ConditionalWeakTable<HubListener, object> ReadyHubs = new();
        private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);
        private const int ProbeAttempts = 10;

        // ASP.NET Core SignalR answers the handshake before it runs the hub's OnConnectedAsync, which is where the
        // connection joins its tab's group (BatchCommandResultHub), and the results are sent to that group. So
        // HubListener.StartAsync (session.ListenAsync) can return before the group is joined, and a run started at once
        // loses its first message(s) (seen: StatementStarted) while later ones arrive. Before the first real run on a
        // hub, a trivial run is posted until its CommandFinished arrives: then the group is joined. Only for the SQL Server
        // tests: the PostgreSQL harness (ApiSession, HubListener) has the same latent race and is left unchanged on purpose.
        public static async Task EnsureListeningAsync(ApiSession session, string connectionId, HubListener hub, string database = Database)
        {
            if (ReadyHubs.TryGetValue(hub, out _))
            {
                return;
            }

            for (var attempt = 0; attempt < ProbeAttempts; attempt++)
            {
                var probeId = Guid.NewGuid().ToString();
                var response = await PostExecuteAsync(session, connectionId, "select 1", probeId, database);
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                try
                {
                    await hub.WaitForFinishedAsync(probeId, ProbeTimeout);
                    ReadyHubs.Add(hub, new object());
                    return;
                }
                catch (TimeoutException)
                {
                    // The group wasn't joined yet, or the probe's message went before it; try again.
                }
            }

            throw new InvalidOperationException($"The hub received no message after {ProbeAttempts} probe runs.");
        }

        public static async Task<QueryRun> RunAsync(ApiSession session, string connectionId, string sql, HubListener hub, string database = Database, string plan = "None")
        {
            await EnsureListeningAsync(session, connectionId, hub, database);
            var executionId = Guid.NewGuid().ToString();
            var response = await PostExecuteAsync(session, connectionId, sql, executionId, database, plan);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

            var finished = await hub.WaitForFinishedAsync(executionId, RunTimeout);
            return new QueryRun(executionId, hub.Statements(executionId), hub.Batches(executionId), finished,
                hub.StatementResults(executionId), hub.Notices(executionId), hub.Arrival(executionId));
        }
    }
}
