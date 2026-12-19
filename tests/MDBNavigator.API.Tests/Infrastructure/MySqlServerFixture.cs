using DotNet.Testcontainers.Containers;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // What the MySQL and the MariaDB fixtures share: the sample schema, the accounts, and the way tests connect. Each server has
    // its own container (about 360 MB for MySQL, 100 to 130 MB for MariaDB) and its own collection, so a fact written once runs
    // against both (MySqlSchemaTests and the others are abstract, with one sealed class per server).
    // The app comes from an AppFixture, used as it is: that also brings a PostgreSQL container, so a test can open both server
    // types side by side. Tests that depend on state use a fresh account (App.NewUserAsync).
    public abstract class MySqlServerFixture : IAsyncLifetime
    {
        public const string Database = "smoke";
        public const string RootUser = "root";
        public const string RootPassword = "Smoke-root-1";
        public const string ReaderUser = "schema_reader";
        public const string ReaderPassword = "Schema-reader-1";
        public const string LimitedUser = "schema_limited";
        public const string LimitedPassword = "Schema-limited-1";
        public const string NothingUser = "schema_nothing";
        public const string NothingPassword = "Schema-nothing-1";

        // Read-only for the tests: nobody changes these objects. Run in the container as root, in the database "smoke".
        private const string SampleSchema = """
            CREATE TABLE smoke_items (id int NOT NULL PRIMARY KEY, name varchar(50) NOT NULL, note text NULL);
            INSERT INTO smoke_items VALUES (1, 'one', NULL), (2, 'two', 'x');
            CREATE VIEW smoke_items_view AS SELECT id, name FROM smoke_items;
            CREATE FUNCTION smoke_add(a int, b int) RETURNS int DETERMINISTIC RETURN a + b;
            CREATE PROCEDURE smoke_noop() SELECT 1;
            CREATE TABLE `Mixed ``Case``` (`Order Id` int NOT NULL PRIMARY KEY, `No"te` text NULL);
            CREATE DATABASE schema_other;
            CREATE TABLE schema_other.ref_t (a int NOT NULL, b int NOT NULL, PRIMARY KEY (a, b));
            CREATE TABLE schema_types (
                id int unsigned NOT NULL AUTO_INCREMENT,
                big bigint unsigned NULL,
                flag tinyint(1) NULL,
                code varchar(10) NOT NULL DEFAULT 'x',
                mood enum('A','b''c') NULL,
                amount decimal(10,2) NULL,
                made datetime(3) NULL,
                doc json NULL,
                twice decimal(12,2) GENERATED ALWAYS AS (amount * 2) STORED,
                item_id int NULL,
                other_a int NULL,
                other_b int NULL,
                PRIMARY KEY (id),
                CONSTRAINT UQ_code UNIQUE (code),
                KEY IX_made (made DESC, code(3)),
                CONSTRAINT FK_item FOREIGN KEY (item_id) REFERENCES smoke_items (id),
                CONSTRAINT FK_other FOREIGN KEY (other_a, other_b) REFERENCES schema_other.ref_t (a, b),
                CONSTRAINT CK_amount CHECK (amount >= 0)
            );
            CREATE TABLE schema_same_name (a int NULL, CONSTRAINT x UNIQUE (a), CONSTRAINT x FOREIGN KEY (a) REFERENCES smoke_items (id));
            CREATE VIEW schema_sort_b AS SELECT 1 AS x;
            CREATE VIEW schema_sort_a AS SELECT 1 AS x;
            CREATE USER 'schema_reader'@'%' IDENTIFIED BY 'Schema-reader-1';
            GRANT SELECT ON smoke.* TO 'schema_reader'@'%';
            CREATE USER 'schema_limited'@'%' IDENTIFIED BY 'Schema-limited-1';
            GRANT SELECT (id) ON smoke.smoke_items TO 'schema_limited'@'%';
            CREATE USER 'schema_nothing'@'%' IDENTIFIED BY 'Schema-nothing-1';
            """;

        public AppFixture App { get; } = new();
        public string Host { get; private set; } = "";
        public int Port { get; private set; }

        public abstract bool IsMariaDb { get; }
        protected abstract DockerContainer Container { get; }
        // MySqlBuilder.MySqlPort or MariaDbBuilder.MariaDbPort.
        protected abstract int ContainerPort { get; }
        // What only this server can have, run after SampleSchema.
        protected abstract string OwnSchema { get; }
        protected abstract Task<ExecResult> ExecScriptAsync(string sql);

        // For a test that needs objects of its own, which it must drop again (also when it fails): the other tests assume the
        // objects above and nothing else. Runs as root in the database smoke.
        public async Task RunScriptAsync(string sql)
        {
            var result = await ExecScriptAsync(sql);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"The script failed (exit code {result.ExitCode}): {result.Stdout}{result.Stderr}");
            }
        }

        public async Task InitializeAsync()
        {
            await Task.WhenAll(Container.StartAsync(), App.InitializeAsync());
            Host = Container.Hostname;
            Port = Container.GetMappedPublicPort(ContainerPort);

            foreach (var sql in new[] { SampleSchema, OwnSchema })
            {
                var schema = await ExecScriptAsync(sql);
                if (schema.ExitCode != 0)
                {
                    throw new InvalidOperationException($"The sample schema failed (exit code {schema.ExitCode}): {schema.Stdout}{schema.Stderr}");
                }
            }
        }

        public async Task DisposeAsync()
        {
            await App.DisposeAsync();
            await Container.DisposeAsync();
        }

        public object ConnectBody(string userName = RootUser, string? password = RootPassword, string? databaseName = Database, string? encryption = null) => new
        {
            serverType = "MySQL",
            serverName = Host,
            port = Port,
            userName,
            password,
            databaseName,
            encryption
        };

        // ApiSession.ConnectAsync connects to PostgreSQL; this is its MySQL twin. Returns the connection id.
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
