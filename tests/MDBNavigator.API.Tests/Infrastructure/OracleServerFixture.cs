using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Testcontainers.Oracle;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // What the Oracle Free and XE fixtures share: the sample schema, the accounts, and the way tests connect. Mirrors MySqlServerFixture:
    // each server has its own container and collection, so a fact written once runs against both. A server takes about 2.6 GB of memory,
    // so only one of the two runs at a time.
    // The app comes from an AppFixture, used as it is: that also brings a PostgreSQL container, so a test can open both server types side
    // by side.
    public abstract class OracleServerFixture : IAsyncLifetime
    {
        public const string User = "smoke";
        // Also SYSTEM's.
        public const string Password = "Smoke-app-1";
        public const string UserPassword = "Schema-user-1";
        public const string ReaderUser = "schema_reader";
        public const string LockedUser = "schema_locked";
        public const string ExpiredUser = "schema_expired";
        public const string NothingUser = "schema_nothing";
        // In quotes, so the name keeps its case.
        public const string MixedCaseUser = "Mixed Case";
        // Its password has characters that mean something in a connection string.
        public const string QuotedPasswordUser = "schema_quoted";
        public const string QuotedPassword = "Se'cr;et=1 x";
        // The run tests' own user, so that they change nothing that the tree's tests compare.
        public const string RunnerUser = "schema_runner";
        public const string RunnerSchema = "SCHEMA_RUNNER";
        public const string SystemUser = "system";
        private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(60);
        private int _lastId = 1000;

        private static readonly SemaphoreSlim OneServer = new(1, 1);

        // Read-only for the tests: nobody changes these objects. Run as SYSTEM.
        private const string SystemSchema = """
            create user schema_reader identified by "Schema-user-1";
            grant create session to schema_reader;
            create user schema_locked identified by "Schema-user-1" account lock;
            grant create session to schema_locked;
            create user schema_expired identified by "Schema-user-1" password expire;
            grant create session to schema_expired;
            create user schema_nothing identified by "Schema-user-1";
            create user schema_empty identified by "Schema-user-1";
            grant create session to schema_empty;
            create user "Mixed Case" identified by "Schema-user-1" quota unlimited on users;
            grant create session to "Mixed Case";
            create table "Mixed Case".t (x number primary key);
            create user schema_quoted identified by "Se'cr;et=1 x";
            grant create session to schema_quoted;
            create user schema_runner identified by "Schema-user-1" quota unlimited on users;
            grant create session, create table, create procedure, create trigger, create view to schema_runner;
            create table schema_runner.run_rows (id number primary key, v varchar2(100));
            create table schema_runner.run_late (id number constraint ck_late check (id > 0) deferrable initially deferred);
            create table schema_runner.run_big as select level id, rpad('x', 200, 'x') s from dual connect by level <= 100000;
            create table schema_runner.run_values (id number, c clob, b blob, l long);
            create type schema_runner.run_point as object (x number);
            /
            create table schema_runner.run_points (p schema_runner.run_point);
            insert into schema_runner.run_points values (schema_runner.run_point(1));
            commit;
            """;

        // Run as smoke.
        private const string SampleSchema = """
            create table smoke_items (id number(10) primary key, name varchar2(50 char) not null, note clob);
            create view smoke_items_view as select id, name from smoke_items;
            create materialized view smoke_items_mv as select id, name from smoke_items;
            create function smoke_add(a number, b number) return number is begin return a + b; end;
            /
            create procedure smoke_noop is begin null; end;
            /
            create procedure smoke_broken is begin nosuch(); end;
            /
            create package smoke_pack is procedure inside; end;
            /
            create table "Mixed Case" ("Order Id" number(10) primary key, "Größe" number);
            create type smoke_list as table of varchar2(10);
            /
            create table schema_nested (x number, y smoke_list) nested table y store as schema_nested_store;
            create table schema_iot (x number primary key, y clob) organization index overflow;
            create global temporary table schema_temp (x number);
            create table schema_gone (x number);
            drop table schema_gone;
            create table schema_types (
              id number(10) generated always as identity primary key,
              code varchar2(20 char) not null, bytes varchar2(30 byte), wide nvarchar2(10), fixed char(3),
              any_number number, amount number(10,2), whole number(*,0), approx float, dbl binary_double,
              made date, moment timestamp(9) with time zone, span interval day(3) to second(4),
              doc clob, raw16 raw(16), xml xmltype, list smoke_list,
              upper_code as (upper(code)), hidden number invisible,
              item_id number(10), nn number constraint nn_named not null,
              constraint uq_code unique (code), constraint ck_amount check (amount > 0), constraint fk_item foreign key (item_id) references smoke_items (id)
            ) nested table list store as schema_types_list;
            create index ix_lower on schema_types (lower(code));
            create unique index ux_wide on schema_types (wide);
            """;

        private readonly OracleContainer _container;
        private bool _holdsServer;

        protected OracleServerFixture(string image, string service)
        {
            Service = service;
            _container = new OracleBuilder(image)
                .WithUsername(User)
                .WithPassword(Password)
                // Or sqlplus spoils the "ö" in the script.
                .WithEnvironment("NLS_LANG", ".AL32UTF8")
                .Build();
        }

        public AppFixture App { get; } = new();
        public LimitsAppFixture Limits { get; } = new();
        public string Service { get; }
        public string Host { get; private set; } = "";
        public int Port { get; private set; }

        public async Task InitializeAsync()
        {
            // It sets a property of the driver, which works only before the first connection of the process, and tests open some of their own.
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(OracleConnections).TypeHandle);
            await OneServer.WaitAsync();
            _holdsServer = true;
            await Task.WhenAll(_container.StartAsync(), App.InitializeAsync(), Limits.InitializeAsync());
            Host = _container.Hostname;
            Port = _container.GetMappedPublicPort(OracleBuilder.OraclePort);

            await RunAsSystemAsync(SystemSchema);
            await RunScriptAsync(SampleSchema);
        }

        // Released only here: xUnit calls this also when InitializeAsync failed.
        public async Task DisposeAsync()
        {
            try
            {
                await App.DisposeAsync();
                await Limits.DisposeAsync();
                await _container.DisposeAsync();
            }
            finally
            {
                if (_holdsServer)
                {
                    OneServer.Release();
                }
            }
        }

        // As smoke. sqlplus ends with exit code 0 also after a statement that failed, unless the script says otherwise.
        public async Task RunScriptAsync(string sql)
            => Check(await _container.ExecScriptAsync("whenever sqlerror exit failure\n" + sql + "\nexit\n"));

        public async Task RunAsSystemAsync(string sql)
        {
            var path = $"/tmp/{Guid.NewGuid():N}.sql";
            await _container.CopyAsync(Encoding.UTF8.GetBytes("whenever sqlerror exit failure\n" + sql + "\nexit\n"), path);
            Check(await _container.ExecAsync(["sqlplus", "-s", $"system/{Password}@//localhost:1521/{Service}", $"@{path}"]));
        }

        // As SYS, which alone may give a right to one of its own views (V_$SESSION).
        public async Task RunAsSysAsync(string sql)
        {
            var path = $"/tmp/{Guid.NewGuid():N}.sql";
            await _container.CopyAsync(Encoding.UTF8.GetBytes($"whenever sqlerror exit failure\nalter session set container = {Service};\n{sql}\nexit\n"), path);
            Check(await _container.ExecAsync(["sqlplus", "-s", "/", "as", "sysdba", $"@{path}"]));
        }

        private static void Check(DotNet.Testcontainers.Containers.ExecResult result)
        {
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"The script failed (exit code {result.ExitCode}): {result.Stdout}{result.Stderr}");
            }
        }

        // serviceName null: the server's own; "": none.
        public object ConnectBody(string userName = User, string? password = Password, string? serviceName = null, string? encryption = null) => new
        {
            serverType = "Oracle",
            serverName = Host,
            port = Port,
            userName,
            password,
            databaseName = serviceName ?? Service,
            encryption
        };

        // ApiSession.ConnectAsync connects to PostgreSQL; this is its Oracle twin. Returns the connection id.
        public async Task<string> ConnectAsync(ApiSession session, object? body = null)
        {
            var response = await session.Client.PostAsJsonAsync("/api/databaseConnection/connect", body ?? ConnectBody());
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, text);
            var connectionId = JsonSerializer.Deserialize<JsonElement>(text).GetProperty("connectionId").GetString();
            Assert.False(string.IsNullOrEmpty(connectionId));
            return connectionId;
        }

        // ApiSession.PostExecuteAsync and RunAsync run in PostgreSQL's database; these are their Oracle twins, in the run user's own schema.
        // plan: "Estimate" or "Analyze", left out of the body when null.
        public static Task<HttpResponseMessage> PostExecuteAsync(ApiSession session, string connectionId, string sql, string executionId, string? plan = null)
            => plan is null
                ? session.Client.PostAsJsonAsync("/api/databaseCommand", new { connectionId, databaseName = RunnerSchema, cmdQuery = sql, executionId })
                : session.Client.PostAsJsonAsync("/api/databaseCommand", new { connectionId, databaseName = RunnerSchema, cmdQuery = sql, executionId, plan });

        public static async Task<QueryRun> RunAsync(ApiSession session, string connectionId, string sql, HubListener hub, string? plan = null)
        {
            var executionId = Guid.NewGuid().ToString();
            var response = await PostExecuteAsync(session, connectionId, sql, executionId, plan);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

            var finished = await hub.WaitForFinishedAsync(executionId, RunTimeout);
            return new QueryRun(executionId, hub.Statements(executionId), hub.Batches(executionId), finished,
                hub.StatementResults(executionId), hub.Notices(executionId), hub.Arrival(executionId));
        }

        // One number as SYSTEM, over a connection of its own: for what a test must check outside the app.
        public async Task<long> ScalarAsync(string sql)
        {
            await using var connection = new OracleConnection(new OracleConnectionStringBuilder
            {
                DataSource = $"{Host}:{Port}/{Service}",
                UserID = SystemUser,
                Password = Password,
                Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }

        // The provider's client without the app. port: a proxy's on this machine. schema: null for the user's own.
        internal async Task<OracleClient> OpenAsync(string user = RunnerUser, string password = UserPassword, int? port = null, string? schema = null)
        {
            var settings = new ConnectionSettings
            {
                ServerType = ServerType.Oracle,
                ServerName = port is null ? Host : "127.0.0.1",
                Port = port ?? Port,
                UserName = user,
                Password = password,
                DatabaseName = Service
            };
            var addresses = port is null ? await Dns.GetHostAddressesAsync(Host) : [IPAddress.Loopback];
            return await OracleClient.OpenAsync(settings, addresses, schema, CancellationToken.None);
        }

        // Whether nothing of the user is running in the server any more, asked every 200 ms. An idle connection of the pool may still be
        // there. Not for SystemUser: the session that asks is active itself.
        public async Task<bool> NothingRunsAsync(string user, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (await ScalarAsync($"select count(*) from v$session where username = upper('{user}') and status = 'ACTIVE'") != 0)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    return false;
                }
                await Task.Delay(200);
            }
            return true;
        }

        // A number that no other test of this server has used for a row.
        public int NextId() => Interlocked.Increment(ref _lastId);
    }
}
