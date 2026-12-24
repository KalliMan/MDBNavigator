using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // SQL Server's side of ServerActivityTests. The sessions listed and ended here are connections each fact opens itself,
    // outside the app and named after it, so no other test's session is ever touched.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerActivityTests
    {
        private const int SessionKilled = 596;

        private readonly SqlServerAppFixture _fixture;

        public SqlServerActivityTests(SqlServerAppFixture fixture) => _fixture = fixture;

        private string ConnectionString(string application, bool pooling = false, string user = SqlServerAppFixture.SaUser, string password = SqlServerAppFixture.SaPassword)
            => new SqlConnectionStringBuilder
            {
                DataSource = $"{_fixture.Host},{_fixture.Port}",
                InitialCatalog = SqlServerAppFixture.Database,
                UserID = user,
                Password = password,
                TrustServerCertificate = true,
                ApplicationName = application,
                Pooling = pooling,
                ConnectRetryCount = 0
            }.ConnectionString;

        private async Task<SqlConnection> OpenAsync(string application, bool pooling = false)
        {
            // SqlClient's native network library is not in the build; the provider switches to the managed one, and that has
            // to happen before the process's first SqlConnection.
            RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);
            var connection = new SqlConnection(ConnectionString(application, pooling));
            await connection.OpenAsync();
            return connection;
        }

        private static string NewName() => $"activity_{Guid.NewGuid():N}";

        private static async Task<object?> RunAsync(SqlConnection connection, string sql)
        {
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
            return await command.ExecuteScalarAsync();
        }

        private static async Task<JsonElement> GetAsync(ApiSession session, string list, string connectionId)
            => await (await session.Client.GetAsync($"/api/serverActivity/{list}/{connectionId}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

        private static async Task<JsonElement?> FindAsync(ApiSession session, string connectionId, string application)
            => (await GetAsync(session, "sessions", connectionId)).GetProperty("sessions").EnumerateArray()
                .Cast<JsonElement?>().SingleOrDefault(s => s!.Value.GetProperty("applicationName").GetString() == application);

        // A statement sent without waiting for it shows in the list a moment later.
        private static async Task<JsonElement> WaitForAsync(ApiSession session, string connectionId, string application, Func<JsonElement, bool> condition)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (true)
            {
                var found = await FindAsync(session, connectionId, application);
                if (found is { } element && condition(element))
                {
                    return element;
                }

                Assert.True(DateTime.UtcNow < deadline, $"The session list never showed '{application}' as expected, but: {found}");
                await Task.Delay(100);
            }
        }

        private static Task<HttpResponseMessage> TerminateAsync(ApiSession session, string connectionId, JsonElement target)
            => session.Client.PostAsJsonAsync($"/api/serverActivity/terminate/{connectionId}",
                new { pid = target.GetProperty("pid").GetInt32(), sessionKey = target.GetProperty("sessionKey").GetString() });

        private static async Task<bool> DoneAsync(Task<HttpResponseMessage> request)
            => (await (await request.ShouldBeAsync(HttpStatusCode.OK)).JsonAsync()).GetProperty("done").GetBoolean();

        // A login that sees every session and reads every table, but may not end a session and doesn't own the database. The
        // action gets its connect body. At the end it is only disabled: it can't be dropped while the app's pooled
        // connection uses it.
        private async Task WithWatcherAsync(string name, Func<object, Task> action)
        {
            await using var admin = await OpenAsync(name + "_admin");
            await RunAsync(admin, $"create login {name} with password = 'Activity-1-watcher'; create user {name} for login {name}; alter role db_datareader add member {name}; use master; grant view server state to {name}; use smoke;");
            try
            {
                await action(_fixture.ConnectBody(name, "Activity-1-watcher"));
            }
            finally
            {
                await RunAsync(admin, $"drop user {name}; alter login {name} disable;");
            }
        }

        private static int[] BlockedBy(JsonElement session) => session.GetProperty("blockedBy").EnumerateArray().Select(id => id.GetInt32()).ToArray();

        [Fact]
        public async Task Sessions_lists_a_running_statement_but_not_the_request_itself()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            await using var sleeper = await OpenAsync(name);
            using var stop = new CancellationTokenSource();
            await using var command = new SqlCommand("print 'before'; waitfor delay '00:00:30'; print 'after';", sleeper);
            var running = command.ExecuteNonQueryAsync(stop.Token);

            // The statement is listed a moment before the server says what it waits for.
            var found = await WaitForAsync(session, connectionId, name, s => s.GetProperty("state").GetString() == "active" && s.GetProperty("waitEvent").GetString() == "WAITFOR");

            // The statement that runs, not its whole batch.
            Assert.Equal("waitfor delay '00:00:30';", found.GetProperty("query").GetString()?.Trim());
            Assert.Equal(sleeper.ServerProcessId, found.GetProperty("pid").GetInt32());
            Assert.Equal("smoke", found.GetProperty("database").GetString());
            Assert.Equal("sa", found.GetProperty("userName").GetString());
            Assert.Equal(JsonValueKind.Null, found.GetProperty("transactionSeconds").ValueKind);
            // Measured on the server with its own clock.
            Assert.InRange(found.GetProperty("querySeconds").GetInt64(), 0, 30);

            var all = await GetAsync(session, "sessions", connectionId);
            Assert.Equal(JsonValueKind.Null, all.GetProperty("missingPermission").ValueKind);
            // Active: an idle connection of the app's pool may well have asked for a list before.
            Assert.DoesNotContain(all.GetProperty("sessions").EnumerateArray(),
                s => s.GetProperty("state").GetString() == "active" && (s.GetProperty("query").GetString() ?? "").Contains("@sessions"));

            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<Exception>(() => running);
        }

        [Fact]
        public async Task Sessions_says_who_waits_for_whom()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            await using var first = await OpenAsync(name + "_1");
            await using var second = await OpenAsync(name + "_2");
            await using var third = await OpenAsync(name + "_3");

            // Application locks, so no table is needed: first holds a; second holds b and waits for a; third waits for b.
            string Lock(string resource) => $"exec sp_getapplock @Resource = '{name}_{resource}', @LockMode = 'Exclusive';";
            await RunAsync(first, "begin transaction; " + Lock("a"));
            var waiting2 = RunAsync(second, "begin transaction; " + Lock("b") + Lock("a"));
            await WaitForAsync(session, connectionId, name + "_2", s => BlockedBy(s).Length > 0);
            var waiting3 = RunAsync(third, "begin transaction; " + Lock("b"));

            var last = await WaitForAsync(session, connectionId, name + "_3", s => BlockedBy(s).Length > 0);
            var middle = (await FindAsync(session, connectionId, name + "_2"))!.Value;
            var holder = (await FindAsync(session, connectionId, name + "_1"))!.Value;

            Assert.Equal([second.ServerProcessId], BlockedBy(last));
            Assert.Equal("LCK_M_X", last.GetProperty("waitEvent").GetString());
            Assert.Equal([first.ServerProcessId], BlockedBy(middle));
            Assert.Empty(BlockedBy(holder));
            Assert.Equal("idle in transaction", holder.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Number, holder.GetProperty("transactionSeconds").ValueKind);
            // The last batch of a session that runs nothing.
            Assert.Contains("sp_getapplock", holder.GetProperty("query").GetString());

            // Ending the first one lets the others go on, and ends nobody else.
            Assert.True(await DoneAsync(TerminateAsync(session, connectionId, holder)));
            await waiting2;
            await RunAsync(second, "commit;");
            await waiting3;
            await RunAsync(third, "commit;");
            await Assert.ThrowsAsync<SqlException>(() => RunAsync(first, "select 1;"));
        }

        [Fact]
        public async Task Terminate_ends_the_session_of_a_running_statement()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            await using var sleeper = await OpenAsync(name);
            var running = RunAsync(sleeper, "waitfor delay '00:00:30';");
            var found = await WaitForAsync(session, connectionId, name, s => s.GetProperty("state").GetString() == "active");

            Assert.True(await DoneAsync(TerminateAsync(session, connectionId, found)));

            var error = await Assert.ThrowsAsync<SqlException>(() => running);
            Assert.Contains(SessionKilled, error.Errors.Cast<SqlError>().Select(e => e.Number));
            // Gone, and asking again is no error.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (await FindAsync(session, connectionId, name) is not null)
            {
                Assert.True(DateTime.UtcNow < deadline, "The ended session stayed in the list.");
                await Task.Delay(100);
            }
            Assert.False(await DoneAsync(TerminateAsync(session, connectionId, found)));
        }

        // The worst mistake this view could make. SQL Server gives a closed session's number to the next connection, and KILL
        // knows only the number.
        [Fact]
        public async Task Terminate_never_ends_another_session_that_got_the_same_number()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            var chosen = await OpenAsync(name);
            var shown = await WaitForAsync(session, connectionId, name, _ => true);
            var number = chosen.ServerProcessId;
            await chosen.DisposeAsync();

            // The server takes the lowest free number, so this usually needs one connection. Those with another number stay
            // open until the end, so they can't be handed out again.
            var others = new List<SqlConnection>();
            try
            {
                SqlConnection? heir = null;
                for (var attempt = 0; attempt < 100 && heir is null; attempt++)
                {
                    var next = await OpenAsync(name + "_heir");
                    others.Add(next);
                    heir = next.ServerProcessId == number ? next : null;
                    if (heir is null)
                    {
                        await Task.Delay(50);
                    }
                }
                Assert.NotNull(heir);

                Assert.False(await DoneAsync(TerminateAsync(session, connectionId, shown)));

                // Without the key nothing is ended: the number alone doesn't say which session is meant.
                var response = await session.Client.PostAsJsonAsync($"/api/serverActivity/terminate/{connectionId}", new { pid = number })
                    .ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.StartsWith("SessionKey is required", await response.ErrorMessageAsync());
                await Task.Delay(200);
                Assert.Equal(1, await RunAsync(heir, "select 1;"));
            }
            finally
            {
                foreach (var other in others)
                {
                    await other.DisposeAsync();
                }
            }
        }

        // A pooled connection keeps its number, and SQL Server starts its session anew for the next user of the pool: by then it
        // works for someone else.
        [Fact]
        public async Task Terminate_leaves_a_pooled_connection_alone_that_was_taken_again()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            await using (var before = await OpenAsync(name, pooling: true))
            {
                await RunAsync(before, "select 1;");
            }
            var shown = (await FindAsync(session, connectionId, name))!.Value;
            await Task.Delay(20);
            await using var after = await OpenAsync(name, pooling: true);
            await RunAsync(after, "select 1;");
            Assert.Equal(shown.GetProperty("pid").GetInt32(), after.ServerProcessId);

            Assert.False(await DoneAsync(TerminateAsync(session, connectionId, shown)));

            await Task.Delay(200);
            Assert.Equal(1, await RunAsync(after, "select 1;"));
        }

        [Fact]
        public async Task Terminate_leaves_system_sessions_alone()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var admin = await OpenAsync(NewName());
            // The lock monitor's session: it runs as long as the server. Most others, number 1 too, are idle workers, which
            // SQL Server ends after some minutes and starts again seconds later.
            var monitor = (string)(await RunAsync(admin, """
                select concat(s.session_id, ' ', convert(nvarchar(23), s.login_time, 126))
                from sys.dm_exec_sessions s join sys.dm_exec_requests r on r.session_id = s.session_id
                where s.is_user_process = 0 and r.command = 'LOCK MONITOR';
                """))!;
            var (pid, key) = (int.Parse(monitor.Split(' ')[0]), monitor.Split(' ')[1]);

            Assert.False(await DoneAsync(session.Client.PostAsJsonAsync($"/api/serverActivity/terminate/{connectionId}", new { pid, sessionKey = key })));
        }

        [Fact]
        public async Task An_ended_session_is_listed_while_it_rolls_back()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            await using var writer = await OpenAsync(name);
            // Changes that take seconds to undo (checked: as long as they took), so that the rollback still runs when the two
            // requests below arrive, also on a slow machine.
            await RunAsync(writer, """
                set nocount on;
                create table #rows (id int identity primary key, text char(100));
                insert #rows select top (200000) 'x' from sys.all_columns a cross join sys.all_columns b;
                begin transaction;
                declare @round int = 0;
                while @round < 18 begin update #rows set text = @round; set @round += 1; end;
                """);
            var shown = (await FindAsync(session, connectionId, name))!.Value;

            Assert.True(await DoneAsync(TerminateAsync(session, connectionId, shown)));

            // At once: one of SQL Server's views answers only when the rollback is done, and the list must not read it then.
            // Ending it again changes nothing and is no error. Both together: after the rollback the session is gone.
            var listed = FindAsync(session, connectionId, name);
            var endedAgain = DoneAsync(TerminateAsync(session, connectionId, shown));
            Assert.Equal("rolling back", (await listed)?.GetProperty("state").GetString());
            Assert.True(await endedAgain);
        }

        [Fact]
        public async Task A_login_without_the_permission_is_told_so()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(SqlServerAppFixture.LimitedUser, SqlServerAppFixture.LimitedPassword));

            var sessions = await GetAsync(session, "sessions", connectionId);
            Assert.Empty(sessions.GetProperty("sessions").EnumerateArray());
            Assert.Equal("VIEW SERVER PERFORMANCE STATE", sessions.GetProperty("missingPermission").GetString());

            var locks = await session.Client.GetAsync($"/api/serverActivity/locks/{connectionId}").ShouldBeAsync(HttpStatusCode.BadRequest);
            // Once, not once for each view the query reads.
            Assert.Equal("""
                Msg 300, Level 14, State 1: VIEW SERVER PERFORMANCE STATE permission was denied on object 'server', database 'master'.
                Msg 297, Level 16, State 1: The user does not have permission to perform this action.
                """.ReplaceLineEndings("\n"), await locks.ErrorMessageAsync());
            var sizes = await session.Client.GetAsync($"/api/serverActivity/tableSizes/{connectionId}?database=smoke").ShouldBeAsync(HttpStatusCode.BadRequest);
            Assert.Contains("VIEW DATABASE PERFORMANCE STATE permission denied in database 'smoke'", await sizes.ErrorMessageAsync());
        }

        // Seeing the sessions and ending them are two permissions.
        [Fact]
        public async Task A_login_that_may_not_end_sessions_gets_the_servers_refusal()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var name = NewName();
            await using var target = await OpenAsync(name + "_target");
            await WithWatcherAsync(name, async connectBody =>
            {
                var connectionId = await _fixture.ConnectAsync(session, connectBody);
                var shown = await WaitForAsync(session, connectionId, name + "_target", _ => true);

                var response = await TerminateAsync(session, connectionId, shown).ShouldBeAsync(HttpStatusCode.BadRequest);

                Assert.Contains("User does not have permission to use the KILL statement.", await response.ErrorMessageAsync());
                await Task.Delay(200);
                Assert.Equal(1, await RunAsync(target, "select 1;"));
            });
        }

        [Fact]
        public async Task Locks_lists_each_kind_once_and_the_waiting_ones_first()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            await using var holder = await OpenAsync(name);
            await using var waiter = await OpenAsync(name + "_waiter");
            await RunAsync(holder, $"create table dbo.{name} (id int primary key, note int); insert dbo.{name} values (1, 1), (2, 1), (3, 1);");
            try
            {
                await RunAsync(holder, $"begin transaction; update dbo.{name} set note = 2;");
                var waiting = RunAsync(waiter, $"select count(*) from dbo.{name};");
                await WaitForAsync(session, connectionId, name + "_waiter", s => BlockedBy(s).Length > 0);

                var locks = (await GetAsync(session, "locks", connectionId)).GetProperty("locks").EnumerateArray().ToArray();

                string[] Of(SqlConnection connection, string relation) => locks
                    .Where(l => l.GetProperty("pid").GetInt32() == connection.ServerProcessId && l.GetProperty("relation").GetString() == relation)
                    .Select(l => $"{l.GetProperty("lockType").GetString()} {l.GetProperty("mode").GetString()} {l.GetProperty("granted").GetBoolean()}").ToArray();
                Assert.Equal(["KEY (3) X True", "OBJECT IX True", "PAGE IX True"], Of(holder, "dbo." + name));
                Assert.Contains("KEY S False", Of(waiter, "dbo." + name));
                var granted = locks.Select(l => l.GetProperty("granted").GetBoolean()).ToArray();
                Assert.Equal(granted.Order(), granted);

                await RunAsync(holder, "rollback;");
                await waiting;
            }
            finally
            {
                await RunAsync(holder, $"if @@trancount > 0 rollback; drop table dbo.{name};");
            }
        }

        [Fact]
        public async Task Table_sizes_lists_tables_and_indexed_views_largest_first()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            await using var owner = await OpenAsync(name);
            await RunAsync(owner, $"create table dbo.{name} (id int primary key, text char(500) not null, doc xml, index ix (text)); insert dbo.{name} select top (1000) row_number() over (order by (select 1)), 'x', '<a/>' from sys.all_columns; create primary xml index ixx on dbo.{name} (doc);");
            await RunAsync(owner, $"create view dbo.{name}_view with schemabinding as select id, text from dbo.{name};");
            await RunAsync(owner, $"create unique clustered index ix on dbo.{name}_view (id);");
            try
            {
                var body = await (await session.Client.GetAsync($"/api/serverActivity/tableSizes/{connectionId}?database=smoke").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

                Assert.Equal("smoke", body.GetProperty("databaseName").GetString());
                var tables = body.GetProperty("tables").EnumerateArray().ToArray();
                var table = Assert.Single(tables, t => t.GetProperty("schema").GetString() == "dbo" && t.GetProperty("name").GetString() == name);
                Assert.Equal(1000, table.GetProperty("estimatedRows").GetInt64());
                // sp_spaceused's "reserved", which counts the XML index, is the total.
                await using var command = new SqlCommand($"exec sp_spaceused 'dbo.{name}';", owner);
                await using (var reader = await command.ExecuteReaderAsync())
                {
                    Assert.True(await reader.ReadAsync());
                    Assert.Equal(reader.GetString(reader.GetOrdinal("reserved")), $"{table.GetProperty("totalBytes").GetInt64() / 1024} KB");
                }
                Assert.Equal(table.GetProperty("totalBytes").GetInt64(), table.GetProperty("tableBytes").GetInt64() + table.GetProperty("indexBytes").GetInt64());
                Assert.Contains(tables, t => t.GetProperty("name").GetString() == name + "_view" && t.GetProperty("totalBytes").GetInt64() > 0);
                // A view without an index holds nothing.
                Assert.DoesNotContain(tables, t => t.GetProperty("name").GetString() == "smoke_items_view");
                var totals = tables.Select(t => t.GetProperty("totalBytes").GetInt64()).ToArray();
                Assert.Equal(totals.OrderByDescending(x => x), totals);
            }
            finally
            {
                await RunAsync(owner, $"drop view dbo.{name}_view; drop table dbo.{name};");
            }
        }

        // A SELECT ... INTO keeps its new table locked until its transaction ends. The name of such a table is free to read for
        // the database's owner only, and its size for nobody.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task The_lists_do_not_wait_for_a_table_another_session_creates(bool owner)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var name = NewName();
            await using var creator = await OpenAsync(name + "_creator");

            async Task CheckAsync(object connectBody)
            {
                var connectionId = await _fixture.ConnectAsync(session, connectBody);
                await RunAsync(creator, $"begin transaction; select * into dbo.{name} from sys.all_columns;");

                // A wait ends with the lock timeout after 3 seconds, which is a 400.
                var sizes = await GetAsync(session, "tableSizes", connectionId + "?database=smoke");
                var locks = (await GetAsync(session, "locks", connectionId)).GetProperty("locks").EnumerateArray()
                    .Where(l => l.GetProperty("pid").GetInt32() == creator.ServerProcessId).ToArray();

                Assert.Equal(1, sizes.GetProperty("lockedTables").GetInt32());
                Assert.DoesNotContain(sizes.GetProperty("tables").EnumerateArray(), t => t.GetProperty("name").GetString() == name);
                Assert.Contains(sizes.GetProperty("tables").EnumerateArray(), t => t.GetProperty("name").GetString() == "smoke_items");
                var changing = Assert.Single(locks, l => l.GetProperty("lockType").GetString() == "OBJECT" && l.GetProperty("mode").GetString() == "Sch-M");
                Assert.Equal(owner ? "dbo." + name : null, changing.GetProperty("relation").GetString());

                await RunAsync(creator, "rollback;");
            }

            await (owner ? CheckAsync(_fixture.ConnectBody()) : WithWatcherAsync(name, CheckAsync));
        }

        // An ALTER that waits for a reader's transaction makes everyone who comes after it wait too.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task The_lists_do_not_wait_for_a_table_another_session_waits_to_change(bool owner)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var name = NewName();
            await using var reader = await OpenAsync(name + "_reader");
            await using var changer = await OpenAsync(name + "_changer");
            await RunAsync(reader, $"create table dbo.{name} (id int primary key);");

            async Task CheckAsync(object connectBody)
            {
                var connectionId = await _fixture.ConnectAsync(session, connectBody);
                await RunAsync(reader, $"begin transaction; select count(*) from dbo.{name} with (holdlock);");
                var changing = RunAsync(changer, $"alter table dbo.{name} add note int;");
                await WaitForAsync(session, connectionId, name + "_changer", s => BlockedBy(s).Length > 0);

                var sizes = await GetAsync(session, "tableSizes", connectionId + "?database=smoke");
                var locks = (await GetAsync(session, "locks", connectionId)).GetProperty("locks").EnumerateArray().ToArray();

                Assert.Equal(1, sizes.GetProperty("lockedTables").GetInt32());
                Assert.Contains(sizes.GetProperty("tables").EnumerateArray(), t => t.GetProperty("name").GetString() == "smoke_items");
                var waiting = Assert.Single(locks, l => l.GetProperty("pid").GetInt32() == changer.ServerProcessId && !l.GetProperty("granted").GetBoolean());
                Assert.Equal("Sch-M", waiting.GetProperty("mode").GetString());
                Assert.Equal(owner ? "dbo." + name : null, waiting.GetProperty("relation").GetString());

                await RunAsync(reader, "rollback;");
                await changing;
            }

            try
            {
                await (owner ? CheckAsync(_fixture.ConnectBody()) : WithWatcherAsync(name, CheckAsync));
            }
            finally
            {
                await RunAsync(reader, $"if @@trancount > 0 rollback; drop table dbo.{name};");
            }
        }

        // DB_NAME waits for the session that creates the database: here for a second or two, with a large log file for minutes.
        [Fact]
        public async Task Locks_does_not_wait_for_a_database_another_session_creates()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            await using var creator = await OpenAsync(name);
            var creating = RunAsync(creator, $"create database {name} on (name = data, filename = '/var/opt/mssql/data/{name}.mdf') log on (name = log, filename = '/var/opt/mssql/data/{name}.ldf', size = 2GB);");
            try
            {
                JsonElement[] held = [];
                while (held.Length == 0)
                {
                    Assert.False(creating.IsCompleted, "The lock list never showed the database while it was being created.");
                    held = (await GetAsync(session, "locks", connectionId)).GetProperty("locks").EnumerateArray()
                        .Where(l => l.GetProperty("pid").GetInt32() == creator.ServerProcessId && l.GetProperty("mode").GetString() == "X"
                            && l.GetProperty("lockType").GetString()!.StartsWith("DATABASE")).ToArray();
                }

                Assert.All(held, l => Assert.Equal(JsonValueKind.Null, l.GetProperty("database").ValueKind));
            }
            finally
            {
                await creating;
                await RunAsync(creator, $"drop database {name};");
            }
        }

        // SQL Server 2008's compatibility level, the lowest one that SQL Server 2019 and 2022 still take. A database that came
        // from there by a restore keeps it, and some T-SQL doesn't exist in it.
        [Fact]
        public async Task Everything_works_in_a_database_of_compatibility_level_100()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var name = NewName();
            await using var holder = await OpenAsync(name + "_holder");
            await using var waiter = await OpenAsync(name + "_waiter");
            await RunAsync(holder, $"create database {name}; alter database {name} set compatibility_level = 100;");
            try
            {
                await RunAsync(holder, $"use {name}; create table dbo.old (id int primary key); insert dbo.old values (1); begin transaction; update dbo.old set id = 2;");
                var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(databaseName: name));
                var waiting = RunAsync(waiter, $"select count(*) from {name}.dbo.old;");

                var blocked = await WaitForAsync(session, connectionId, name + "_waiter", s => BlockedBy(s).Length > 0);
                var locks = (await GetAsync(session, "locks", connectionId)).GetProperty("locks").EnumerateArray();
                var sizes = await GetAsync(session, "tableSizes", connectionId + "?database=" + name);

                Assert.Equal([holder.ServerProcessId], BlockedBy(blocked));
                Assert.Contains(locks, l => l.GetProperty("pid").GetInt32() == holder.ServerProcessId && l.GetProperty("relation").GetString() == "dbo.old");
                Assert.Equal("old", Assert.Single(sizes.GetProperty("tables").EnumerateArray()).GetProperty("name").GetString());

                var shown = await WaitForAsync(session, connectionId, name + "_holder", _ => true);
                Assert.True(await DoneAsync(TerminateAsync(session, connectionId, shown)));
                Assert.Equal(1, await waiting);
            }
            finally
            {
                // The app's pooled connection is still in it.
                await RunAsync(waiter, $"use master; alter database {name} set single_user with rollback immediate; drop database {name};");
            }
        }
    }
}
