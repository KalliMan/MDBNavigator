using DotNet.Testcontainers.Containers;
using MySqlConnector;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // What the MySQL and the MariaDB fixtures share: the sample schema, the accounts, and the way tests connect. Each server has
    // its own container (about 420 MB for MySQL after the start, 100 to 130 MB for MariaDB) and its own collection, so a fact written once runs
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

        // The objects of the run tests (CreateRunDatabaseAsync), in a database of their own.
        public const string RunDatabase = "run_tests";
        public const string WriterUser = "run_writer";
        public const string WriterPassword = "Run-writer-1";
        public const string RoleUser = "run_role_user";
        public const string RolePassword = "Run-role-1";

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

        // The objects of the run tests: a database of its own, because the schema tests list everything in "smoke". Made by
        // CreateRunDatabaseAsync as root, in the container; tests of one server run one after another, so no two share it.
        // writer: can't kill what runs inside the procedures and functions of root, which have SQL SECURITY DEFINER.
        private const string RunDatabaseSql = """
            DROP DATABASE IF EXISTS run_tests; CREATE DATABASE run_tests; USE run_tests;
            DROP USER IF EXISTS 'run_writer'@'%'; CREATE USER 'run_writer'@'%' IDENTIFIED BY 'Run-writer-1';
            GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE, CREATE TEMPORARY TABLES, LOCK TABLES ON run_tests.* TO 'run_writer'@'%';
            CREATE TABLE big (id int NOT NULL AUTO_INCREMENT PRIMARY KEY, s varchar(100) NOT NULL);
            INSERT INTO big (s) WITH RECURSIVE n AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM n WHERE i < 1000) SELECT REPEAT('x', 80) FROM n;
            CREATE TABLE written (id int NOT NULL);
            DELIMITER $$
            CREATE FUNCTION note_down(x int) RETURNS int DETERMINISTIC MODIFIES SQL DATA BEGIN INSERT INTO written VALUES (x); RETURN x; END$$
            CREATE VIEW noting AS SELECT note_down(id) AS id FROM big$$
            CREATE VIEW `2024` AS SELECT note_down(id) AS id FROM big$$
            CREATE PROCEDURE two_results() BEGIN SELECT id FROM big LIMIT 1; SELECT id, s FROM big LIMIT 2; UPDATE written SET id = id; END$$
            CREATE PROCEDURE rows_then_error() BEGIN SELECT id FROM big LIMIT 2; SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'after the rows'; END$$
            -- Owned by root, so run_writer can't stop it. The tests call it with more seconds than the app waits.
            CREATE PROCEDURE slow(seconds int) BEGIN WHILE seconds > 0 DO SET seconds = seconds - 1; DO SLEEP(1); END WHILE; END$$
            CREATE PROCEDURE rows_then_slow() BEGIN SELECT a.id FROM big a LIMIT 50; SELECT id FROM big LIMIT 50; SELECT id FROM big LIMIT 50; CALL slow(16); END$$
            -- Also root's: while it runs, the server refuses every kill of run_writer's.
            CREATE FUNCTION hold(x int, tenths int) RETURNS int NO SQL BEGIN WHILE tenths > 0 DO SET tenths = tenths - 1; DO SLEEP(0.1); END WHILE; RETURN x; END$$
            -- Runs as its caller, so it can be killed, but it handles KILL QUERY as an error and goes on.
            CREATE PROCEDURE stubborn() SQL SECURITY INVOKER BEGIN DECLARE i int DEFAULT 0; DECLARE CONTINUE HANDLER FOR SQLEXCEPTION BEGIN END; WHILE i < 25 DO SET i = i + 1; DO SLEEP(1); END WHILE; END$$
            DELIMITER ;
            -- A role that isn't switched on at sign-in, and the only user who has it.
            DROP USER IF EXISTS 'run_role_user'@'%'; CREATE USER 'run_role_user'@'%' IDENTIFIED BY 'Run-role-1';
            DROP ROLE IF EXISTS run_role; CREATE ROLE run_role; GRANT SELECT ON run_tests.noting TO run_role;
            GRANT SELECT ON run_tests.big TO 'run_role_user'@'%'; GRANT run_role TO 'run_role_user'@'%';
            """;

        private const string DropRunDatabaseSql = """
            DROP DATABASE IF EXISTS run_tests; DROP USER IF EXISTS 'run_writer'@'%'; DROP USER IF EXISTS 'run_role_user'@'%'; DROP ROLE IF EXISTS run_role;
            """;

        // Many tests make a database of their own, and the app pools connections per database: each leaves an idle connection
        // behind that the driver closes only after about three minutes. Together they pass the servers' default limit of 151, and
        // then every test that follows fails with "Too many connections".
        protected const string MaxConnectionsOption = "--max-connections=1000";

        private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(30);

        public AppFixture App { get; } = new();
        // A second app, with the run limits of LimitsAppFixture, connecting to the same server (the limits tests need other
        // settings, not another server: its PostgreSQL container is the price, about 100 MB and a few seconds).
        public LimitsAppFixture Limits { get; } = new();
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

        public virtual async Task InitializeAsync()
        {
            await Task.WhenAll(Container.StartAsync(), App.InitializeAsync(), Limits.InitializeAsync());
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

        public virtual async Task DisposeAsync()
        {
            await Limits.DisposeAsync();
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

        // ApiSession.PostExecuteAsync and RunAsync run in PostgreSQL's database; these are their MySQL twins, in "smoke" unless
        // the test names another database. plan: "Estimate" or "Analyze", left out of the body when null (as in ApiSession).
        public static Task<HttpResponseMessage> PostExecuteAsync(ApiSession session, string connectionId, string sql, string executionId, string database = Database,
            string? plan = null)
            => plan is null
                ? session.Client.PostAsJsonAsync("/api/databaseCommand", new
                {
                    connectionId,
                    databaseName = database,
                    cmdQuery = sql,
                    executionId
                })
                : session.Client.PostAsJsonAsync("/api/databaseCommand", new
                {
                    connectionId,
                    databaseName = database,
                    cmdQuery = sql,
                    executionId,
                    plan
                });

        public static async Task<QueryRun> RunAsync(ApiSession session, string connectionId, string sql, HubListener hub, string database = Database,
            string? plan = null)
        {
            var executionId = Guid.NewGuid().ToString();
            var response = await PostExecuteAsync(session, connectionId, sql, executionId, database, plan);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

            var finished = await hub.WaitForFinishedAsync(executionId, RunTimeout);
            return new QueryRun(executionId, hub.Statements(executionId), hub.Batches(executionId), finished,
                hub.StatementResults(executionId), hub.Notices(executionId), hub.Arrival(executionId));
        }

        // One number as root, over a connection of its own: for what a test must check outside the app.
        public async Task<long> ScalarAsync(string sql) => Convert.ToInt64(await ValueAsync(sql));

        // The same for one text, for example a sql_mode.
        public async Task<string> TextAsync(string sql) => Convert.ToString(await ValueAsync(sql)) ?? "";

        private async Task<object?> ValueAsync(string sql)
        {
            await using var connection = new MySqlConnection($"Server={Host};Port={Port};User ID={RootUser};Password={RootPassword};Pooling=false");
            await connection.OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        // How many InnoDB transactions the session with this number has open: a test that says "rolled back" also checks that the
        // transaction is gone when the run reports its end, not only that its rows weren't committed.
        public Task<long> OpenTransactionsAsync(long sessionId)
            => ScalarAsync($"select count(*) from information_schema.INNODB_TRX where trx_mysql_thread_id = {sessionId}");

        // Whether nothing of the user is running in the server any more, asked every 200 ms. An idle connection of the pool may still be
        // there. What shows that a stopped statement really ended is the server's own answer here, not the run's.
        public async Task<bool> NothingRunsAsync(string user, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (await ScalarAsync($"select count(*) from information_schema.processlist where user = '{user}' and command <> 'Sleep'") != 0)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    return false;
                }
                await Task.Delay(200);
            }
            return true;
        }

        // Makes the objects of the run tests (RunDatabaseSql). The tests connect as WriterUser with RunDatabase unless they name
        // RoleUser or root. Disposing drops the database, the two users and the role, also when the test failed.
        public async Task<IAsyncDisposable> CreateRunDatabaseAsync()
        {
            try
            {
                await RunScriptAsync(RunDatabaseSql);
            }
            catch
            {
                // Half made: the schema tests list every database, so it mustn't stay.
                await RunScriptAsync(DropRunDatabaseSql);
                throw;
            }
            return new RunDatabaseScope(this);
        }

        private sealed class RunDatabaseScope : IAsyncDisposable
        {
            private readonly MySqlServerFixture _fixture;

            public RunDatabaseScope(MySqlServerFixture fixture) => _fixture = fixture;

            public async ValueTask DisposeAsync() => await _fixture.RunScriptAsync(DropRunDatabaseSql);
        }
    }
}
