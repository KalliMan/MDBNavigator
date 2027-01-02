using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Server activity on Oracle (plan 2.21i); mirrors MySqlActivityTests. The sessions listed and stopped here are connections each fact opens
    // itself, outside the app, and found by their number, so no other test's session is ever touched.
    public abstract class OracleActivityTests
    {
        private const string Sleep = "begin sys.dbms_session.sleep(20); end;";
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

        private readonly OracleServerFixture _fixture;

        protected OracleActivityTests(OracleServerFixture fixture) => _fixture = fixture;

        // The service of the container above the pluggable one.
        protected abstract string RootService { get; }

        private static string NewName() => "ACT_" + Guid.NewGuid().ToString("N")[..16].ToUpperInvariant();

        private object SystemBody(string? service = null) => _fixture.ConnectBody(OracleServerFixture.SystemUser, serviceName: service);

        private sealed record Client(OracleConnection Connection, int Pid) : IAsyncDisposable
        {
            public async Task<object?> RunAsync(string sql)
            {
                await using var command = Connection.CreateCommand();
                command.CommandText = sql;
                return await command.ExecuteScalarAsync();
            }

            public ValueTask DisposeAsync() => Connection.DisposeAsync();
        }

        private async Task<Client> OpenAsync(string user = OracleServerFixture.RunnerUser, string password = OracleServerFixture.UserPassword)
        {
            var connection = new OracleConnection(new OracleConnectionStringBuilder
            {
                DataSource = $"{_fixture.Host}:{_fixture.Port}/{_fixture.Service}",
                UserID = user,
                Password = password,
                Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            var client = new Client(connection, 0);
            return client with { Pid = Convert.ToInt32(await client.RunAsync("select sys_context('USERENV', 'SID') from dual")) };
        }

        private static async Task<JsonElement> GetAsync(ApiSession session, string list, string connectionId)
            => await (await session.Client.GetAsync($"/api/serverActivity/{list}/{connectionId}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

        private static async Task<JsonElement?> FindAsync(ApiSession session, string connectionId, int pid)
            => (await GetAsync(session, "sessions", connectionId)).GetProperty("sessions").EnumerateArray().Cast<JsonElement?>()
                .SingleOrDefault(s => s!.Value.GetProperty("pid").GetInt32() == pid);

        private static async Task<JsonElement> WaitForAsync(ApiSession session, string connectionId, int pid, Func<JsonElement, bool> condition)
        {
            var deadline = DateTime.UtcNow + Timeout;
            while (true)
            {
                var found = await FindAsync(session, connectionId, pid);
                if (found is { } element && condition(element))
                {
                    return element;
                }
                Assert.True(DateTime.UtcNow < deadline, $"The session list never showed session {pid} as expected, but: {found}");
                await Task.Delay(50);
            }
        }

        private static string? Text(JsonElement element, string name) => element.GetProperty(name).GetString();

        private static bool IsActive(JsonElement session) => Text(session, "state") == "active";

        private static int[] BlockedBy(JsonElement session) => session.GetProperty("blockedBy").EnumerateArray().Select(id => id.GetInt32()).ToArray();

        private static Task<HttpResponseMessage> PostAsync(ApiSession session, string action, string connectionId, int pid, string? key)
            => session.Client.PostAsJsonAsync($"/api/serverActivity/{action}/{connectionId}", new { pid, sessionKey = key });

        private static async Task<bool> DoneAsync(ApiSession session, string action, string connectionId, JsonElement target)
            => (await (await PostAsync(session, action, connectionId, target.GetProperty("pid").GetInt32(), Text(target, "sessionKey"))
                .ShouldBeAsync(HttpStatusCode.OK)).JsonAsync()).GetProperty("done").GetBoolean();

        // ORA-01013, alone or inside an ORA-00604 when the server was busy with a question of its own. The driver sometimes wraps it in an
        // OperationCanceledException.
        private static async Task AssertCancelledAsync(Task statement)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => statement);
            Assert.Contains("ORA-01013", Assert.IsType<OracleException>(error is OperationCanceledException ? error.InnerException : error).Message);
        }

        // A table of the run user's, dropped at the end.
        private async Task WithTableAsync(string definition, Func<string, Task> action)
        {
            var name = NewName();
            await _fixture.RunAsSystemAsync($"create table schema_runner.{name} {definition};");
            try
            {
                await action(name);
            }
            finally
            {
                await _fixture.RunAsSystemAsync($"drop table schema_runner.{name} purge;");
            }
        }

        // A user of its own, dropped at the end with the sessions that the app's pool still has.
        private async Task WithUserAsync(string grants, Func<string, Task> action)
        {
            var user = NewName();
            await _fixture.RunAsSysAsync($"create user {user} identified by \"{OracleServerFixture.UserPassword}\";\ngrant create session to {user};\n{grants.Replace("{user}", user)}");
            try
            {
                await action(user);
            }
            finally
            {
                await DropUserAsync(user);
            }
        }

        // A session that was told to end can stay for a moment.
        private Task DropUserAsync(string user) => _fixture.RunAsSystemAsync($@"
begin
  for i in 1 .. 100 loop
    for s in (select sid, serial# as serial from sys.v_$session where username = '{user}') loop
      begin execute immediate 'alter system kill session ''' || s.sid || ',' || s.serial || ''' immediate'; exception when others then null; end;
    end loop;
    begin
      execute immediate 'drop user {user} cascade';
      exit;
    exception when others then
      if i = 100 or sqlcode <> -1940 then raise; end if;
      sys.dbms_session.sleep(0.1);
    end;
  end loop;
end;
/");

        [Fact]
        public async Task Sessions_lists_a_running_statement_and_Cancel_stops_only_that_statement()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody());
            await using var sleeper = await OpenAsync();
            await sleeper.RunAsync("begin dbms_application_info.set_module('activity test', null); end;");
            var running = sleeper.RunAsync(Sleep);

            // The schema is part of the wait: seen once on a server that had just started, it was SYS for a moment.
            var found = await WaitForAsync(session, connectionId, sleeper.Pid,
                s => IsActive(s) && Text(s, "waitEvent") == "PL/SQL lock timer" && Text(s, "database") == "SCHEMA_RUNNER");

            Assert.Equal(Sleep, Text(found, "query"));
            Assert.Equal("SCHEMA_RUNNER", Text(found, "userName"));
            Assert.Equal("activity test", Text(found, "applicationName"));
            Assert.False(string.IsNullOrEmpty(Text(found, "clientAddress")));
            Assert.Matches("^[0-9a-f]{32}$", Text(found, "sessionKey"));
            Assert.InRange(found.GetProperty("querySeconds").GetInt64(), 0, 15);
            Assert.Equal(JsonValueKind.Null, found.GetProperty("transactionSeconds").ValueKind);
            Assert.Empty(BlockedBy(found));
            var all = await GetAsync(session, "sessions", connectionId);
            Assert.Equal(JsonValueKind.Null, all.GetProperty("missingPermission").ValueKind);
            // Neither server is a cluster.
            Assert.Equal(JsonValueKind.Null, all.GetProperty("instance").ValueKind);
            // Not the request's own connection, which would always show itself reading the list.
            Assert.DoesNotContain(all.GetProperty("sessions").EnumerateArray(), s => IsActive(s) && (Text(s, "query") ?? "").Contains("transaction_seconds"));

            Assert.True(await DoneAsync(session, "cancel", connectionId, found));

            await AssertCancelledAsync(running);
            Assert.Equal(1, Convert.ToInt32(await sleeper.RunAsync("select 1 from dual")));
            var idle = await WaitForAsync(session, connectionId, sleeper.Pid, s => Text(s, "state") == "idle");
            // What it ran last.
            Assert.Equal("select 1 from dual", Text(idle, "query"));
            Assert.Equal(JsonValueKind.Null, idle.GetProperty("waitEvent").ValueKind);
        }

        // Oracle keeps CANCEL SQL for an idle session until its next statement, and ends that one.
        [Fact]
        public async Task Cancel_of_a_session_that_runs_nothing_leaves_its_next_statement_alone()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody());
            await using var target = await OpenAsync();
            var shown = await WaitForAsync(session, connectionId, target.Pid, s => Text(s, "state") == "idle");

            Assert.True(await DoneAsync(session, "cancel", connectionId, shown));

            Assert.Equal(1, Convert.ToInt32(await target.RunAsync("select 1 from dual")));
        }

        // Each of the block's statements has an id of its own, and is over in a moment.
        [Fact]
        public async Task Cancel_ends_a_block_of_many_short_statements()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody());
            await using var target = await OpenAsync();
            var running = target.RunAsync("declare n number; begin for i in 1 .. 100000000 loop select count(*) into n from run_rows where id = i; select count(*) into n from run_late where id = i; end loop; end;");
            var shown = await WaitForAsync(session, connectionId, target.Pid, IsActive);

            Assert.True(await DoneAsync(session, "cancel", connectionId, shown));

            await AssertCancelledAsync(running.WaitAsync(Timeout));
            Assert.Equal(1, Convert.ToInt32(await target.RunAsync("select 1 from dual")));
        }

        [Fact]
        public async Task Terminate_ends_the_session_and_a_second_time_does_nothing()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody());
            await using var sleeper = await OpenAsync();
            await using var idler = await OpenAsync();
            var running = sleeper.RunAsync(Sleep);
            var busy = await WaitForAsync(session, connectionId, sleeper.Pid, IsActive);
            var idle = await WaitForAsync(session, connectionId, idler.Pid, _ => true);

            Assert.True(await DoneAsync(session, "terminate", connectionId, busy));
            Assert.True(await DoneAsync(session, "terminate", connectionId, idle));

            await Assert.ThrowsAnyAsync<Exception>(() => running);
            await Assert.ThrowsAnyAsync<Exception>(() => idler.RunAsync("select 1 from dual"));
            var deadline = DateTime.UtcNow + Timeout;
            while (await FindAsync(session, connectionId, sleeper.Pid) is not null || await FindAsync(session, connectionId, idler.Pid) is not null)
            {
                Assert.True(DateTime.UtcNow < deadline, "An ended session stayed in the list.");
                await Task.Delay(100);
            }
            foreach (var target in new[] { busy, idle })
            {
                Assert.False(await DoneAsync(session, "terminate", connectionId, target));
                Assert.False(await DoneAsync(session, "cancel", connectionId, target));
            }
        }

        [Fact]
        public async Task Nothing_is_stopped_without_the_key_from_the_list()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody());
            await using var target = await OpenAsync();
            await using var other = await OpenAsync();
            var running = target.RunAsync("begin sys.dbms_session.sleep(4); end;");
            var key = Text(await WaitForAsync(session, connectionId, target.Pid, IsActive), "sessionKey")!;
            var otherKey = Text(await WaitForAsync(session, connectionId, other.Pid, _ => true), "sessionKey")!;
            // One server, two sessions.
            Assert.Equal(key[..16], otherKey[..16]);
            Assert.NotEqual(key, otherKey);

            foreach (var action in new[] { "cancel", "terminate" })
            {
                var without = await PostAsync(session, action, connectionId, target.Pid, null).ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.Equal(OracleActivityReader.KeyRequired, await without.ErrorMessageAsync());
                var wrong = await (await PostAsync(session, action, connectionId, target.Pid, otherKey).ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();
                Assert.False(wrong.GetProperty("done").GetBoolean());
                var elsewhere = await PostAsync(session, action, connectionId, target.Pid, new string('0', 16) + key[16..]).ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.Equal(OracleActivityReader.OtherServer, await elsewhere.ErrorMessageAsync());
            }

            // The statement ran to its end, and the session is still there.
            await running;
            Assert.Equal(1, Convert.ToInt32(await target.RunAsync("select 1 from dual")));
        }

        [Fact]
        public async Task Sessions_and_locks_say_who_waits_for_whose_row()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody());
            await WithTableAsync("as select level id, 1 v from dual connect by level <= 3", async table =>
            {
                await using var holder = await OpenAsync();
                await using var waiter = await OpenAsync();
                await using var open = holder.Connection.BeginTransaction();
                await holder.RunAsync($"update {table} set v = 2");
                await using var waiting = waiter.Connection.BeginTransaction();
                var update = waiter.RunAsync($"update {table} set v = 3 where id = 1");

                var blocked = await WaitForAsync(session, connectionId, waiter.Pid, s => BlockedBy(s).Length > 0);
                var held = (await FindAsync(session, connectionId, holder.Pid))!.Value;

                Assert.Equal([holder.Pid], BlockedBy(blocked));
                Assert.Equal("active", Text(blocked, "state"));
                Assert.Equal("enq: TX - row lock contention", Text(blocked, "waitEvent"));
                Assert.Equal("idle in transaction", Text(held, "state"));
                Assert.Equal(JsonValueKind.Number, held.GetProperty("transactionSeconds").ValueKind);
                Assert.Equal(JsonValueKind.Null, held.GetProperty("waitEvent").ValueKind);
                Assert.Equal($"update {table} set v = 2", Text(held, "query"));
                Assert.Empty(BlockedBy(held));

                var body = await GetAsync(session, "locks", connectionId);
                var locks = body.GetProperty("locks").EnumerateArray().ToArray();
                string[] Of(Client client) => locks.Where(l => l.GetProperty("pid").GetInt32() == client.Pid)
                    .Select(l => $"{Text(l, "lockType")} {Text(l, "mode")} {l.GetProperty("granted").GetBoolean()} {Text(l, "database")}.{Text(l, "relation")}").ToArray();
                Assert.Equal([$"TM (table) row exclusive True SCHEMA_RUNNER.{table}", "TX (transaction) exclusive True ."], Of(holder));
                Assert.Equal([$"TX (transaction) exclusive False SCHEMA_RUNNER.{table}", $"TM (table) row exclusive True SCHEMA_RUNNER.{table}"], Of(waiter));
                Assert.False(body.GetProperty("onlyWaitedFor").GetBoolean());
                Assert.Equal(JsonValueKind.Null, body.GetProperty("instance").ValueKind);
                var granted = locks.Select(l => l.GetProperty("granted").GetBoolean()).ToArray();
                Assert.Equal(granted.Order(), granted);
                Assert.Equal($"update {table} set v = 3 where id = 1", Text(locks.First(l => l.GetProperty("pid").GetInt32() == waiter.Pid), "query"));

                // Ending the holder lets the other go on, and nothing of the holder's is kept.
                Assert.True(await DoneAsync(session, "terminate", connectionId, held));
                await update.WaitAsync(Timeout);
                await waiting.CommitAsync();
                Assert.Equal(5, await _fixture.ScalarAsync($"select sum(v) from schema_runner.{table}"));
            });
        }

        // The rollback of a long transaction takes as long as its changes did. Meanwhile the session is listed, and asking again is no error.
        // How long the undoing takes differs a lot, and it can be over before the next look: so the state is checked only as long as it shows.
        [Fact]
        public async Task An_ended_session_with_changes_is_never_shown_as_alive_and_its_changes_are_undone()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody());
            await WithTableAsync("as select level id, rpad('x', 200, 'x') s from dual connect by level <= 50000", async table =>
            {
                await using var writer = await OpenAsync();
                await using var open = writer.Connection.BeginTransaction();
                await writer.RunAsync($"update {table} set s = rpad('y', 200, 'y')");
                var shown = await WaitForAsync(session, connectionId, writer.Pid, s => Text(s, "state") == "idle in transaction");

                Assert.True(await DoneAsync(session, "terminate", connectionId, shown));

                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
                while (await FindAsync(session, connectionId, writer.Pid) is { } ending && Text(ending, "sessionKey") == Text(shown, "sessionKey"))
                {
                    Assert.Contains(Text(ending, "state"), new[] { "rolling back", "killed" });
                    // Both are answered, whether it is still there by then or not.
                    await DoneAsync(session, "cancel", connectionId, ending);
                    await DoneAsync(session, "terminate", connectionId, ending);
                    Assert.True(DateTime.UtcNow < deadline, "The session never went away.");
                    await Task.Delay(50);
                }
                Assert.Equal(50000, await _fixture.ScalarAsync($"select count(*) from schema_runner.{table} where s like 'x%'"));
            });
        }

        // An emoji counts as two in Oracle's SUBSTR, and the app reads the text in two pieces: this one lies where they meet.
        [Fact]
        public async Task A_long_statement_is_shown_up_to_its_limit_also_with_an_emoji_between_the_pieces()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody());
            await using var target = await OpenAsync();
            var emoji = "select /*" + new string('a', 990) + string.Concat(Enumerable.Repeat("\U0001F600", 20)) + "*/ 1 from dual";
            var plain = "select /*" + new string('\u20ac', 2100) + "*/ 1 from dual";
            // Oracle's own copy of the text ends too early, by one for each emoji.
            foreach (var (sql, expected) in new[] { (emoji, emoji[..^20]), (plain, plain[..2000]) })
            {
                await target.RunAsync(sql);

                Assert.Equal(expected, Text((await FindAsync(session, connectionId, target.Pid))!.Value, "query"));
                // The same text, in its first piece.
                await GetAsync(session, "locks", connectionId);
            }
        }

        [Fact]
        public async Task A_user_without_the_role_hears_which_one_and_sees_the_sessions_as_soon_as_it_is_given()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            await using var target = await OpenAsync();
            await WithUserAsync("", async user =>
            {
                var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(user, OracleServerFixture.UserPassword));

                var list = await GetAsync(session, "sessions", connectionId);
                Assert.Empty(list.GetProperty("sessions").EnumerateArray());
                Assert.Equal("SELECT_CATALOG_ROLE", Text(list, "missingPermission"));
                var locks = await session.Client.GetAsync($"/api/serverActivity/locks/{connectionId}").ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.Equal(OracleActivityReader.NeedsCatalog, await locks.ErrorMessageAsync());
                foreach (var action in new[] { "cancel", "terminate" })
                {
                    var key = Text((await FindAsync(session, await _fixture.ConnectAsync(session, SystemBody()), target.Pid))!.Value, "sessionKey");
                    var response = await PostAsync(session, action, connectionId, target.Pid, key).ShouldBeAsync(HttpStatusCode.BadRequest);
                    Assert.Equal(OracleActivityReader.NeedsCatalog, await response.ErrorMessageAsync());
                }

                await _fixture.RunAsSystemAsync($"grant select_catalog_role to {user};");

                // The first answer may still come from the old session of the pool, the second can't.
                await GetAsync(session, "sessions", connectionId);
                Assert.NotNull(await FindAsync(session, connectionId, target.Pid));
                await GetAsync(session, "locks", connectionId);
            });
        }

        [Fact]
        public async Task A_role_given_to_a_role_of_the_user_counts_with_the_next_request()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var role = NewName();
            await _fixture.RunAsSystemAsync($"create role {role};");
            try
            {
                await WithUserAsync($"grant {role} to {{user}};\n", async user =>
                {
                    var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(user, OracleServerFixture.UserPassword));
                    Assert.Equal("SELECT_CATALOG_ROLE", Text(await GetAsync(session, "sessions", connectionId), "missingPermission"));

                    await _fixture.RunAsSystemAsync($"grant select_catalog_role to {role};");

                    // As above: the second answer can't come from the old session.
                    await GetAsync(session, "sessions", connectionId);
                    Assert.Equal(JsonValueKind.Null, (await GetAsync(session, "sessions", connectionId)).GetProperty("missingPermission").ValueKind);
                });
            }
            finally
            {
                await _fixture.RunAsSystemAsync($"drop role {role};");
            }
        }

        // It is idle for Oracle and keeps the statement's id: the time has to be that statement's, not the one's before.
        [Fact]
        public async Task A_result_that_is_read_in_part_has_the_time_of_its_own_statement()
        {
            const string sql = "select level from dual connect by level <= 100000";
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody());
            await using var target = await OpenAsync();
            await target.RunAsync("select 1 from dual");
            await Task.Delay(TimeSpan.FromSeconds(5));
            await using var command = target.Connection.CreateCommand();
            command.CommandText = sql;
            command.FetchSize = 1024;
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());

            var shown = await WaitForAsync(session, connectionId, target.Pid, s => Text(s, "state") == "idle");

            Assert.Equal(sql, Text(shown, "query"));
            Assert.InRange(shown.GetProperty("querySeconds").GetInt64(), 0, 3);
        }

        // The least that is needed, and no role. Seeing sessions and ending them are two rights.
        [Fact]
        public async Task Four_views_are_enough_to_see_and_ALTER_SYSTEM_to_end()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            await using var target = await OpenAsync();
            await using var open = target.Connection.BeginTransaction();
            await target.RunAsync("insert into run_rows (id, v) values (-1, 'activity')");
            var grants = string.Concat(new[] { "session", "transaction", "lock", "sql" }.Select(view => $"grant select on sys.v_${view} to {{user}};\n"));
            await WithUserAsync(grants, async user =>
            {
                var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(user, OracleServerFixture.UserPassword));
                var shown = await WaitForAsync(session, connectionId, target.Pid, s => Text(s, "state") == "idle in transaction");
                Assert.Equal("insert into run_rows (id, v) values (-1, 'activity')", Text(shown, "query"));
                var locks = (await GetAsync(session, "locks", connectionId)).GetProperty("locks").EnumerateArray().Where(l => l.GetProperty("pid").GetInt32() == target.Pid).ToArray();
                // The table's name only for those who may see the table.
                Assert.Equal(["TM (table)", "TX (transaction)"], locks.Select(l => Text(l, "lockType")));
                Assert.All(locks, l => Assert.Equal(JsonValueKind.Null, l.GetProperty("relation").ValueKind));
                var refused = await PostAsync(session, "terminate", connectionId, target.Pid, Text(shown, "sessionKey")).ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.Equal(OracleActivityReader.NeedsAlterSystem, await refused.ErrorMessageAsync());
                var running = target.RunAsync(Sleep);
                var busy = await WaitForAsync(session, connectionId, target.Pid, IsActive);
                var notCancelled = await PostAsync(session, "cancel", connectionId, target.Pid, Text(busy, "sessionKey")).ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.Equal(OracleActivityReader.NeedsAlterSystem, await notCancelled.ErrorMessageAsync());

                await _fixture.RunAsSystemAsync($"grant alter system to {user};");

                Assert.True(await DoneAsync(session, "cancel", connectionId, busy));
                await AssertCancelledAsync(running);
                Assert.True(await DoneAsync(session, "terminate", connectionId, busy));
                await Assert.ThrowsAnyAsync<Exception>(() => target.RunAsync("select 1 from dual"));
            });
        }

        // The container above lists the sessions of all. An object's number means something else there, so it gets no name; and a text of V$SQL
        // read with DBMS_LOB was an ORA-00600 there.
        [Fact]
        public async Task In_the_root_container_the_lists_work_without_wrong_names()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody(RootService));
            await using var target = await OpenAsync();
            await using var open = target.Connection.BeginTransaction();
            await target.RunAsync("insert into run_rows (id, v) values (-2, 'activity')");

            var shown = await WaitForAsync(session, connectionId, target.Pid, s => Text(s, "state") == "idle in transaction");
            var locks = (await GetAsync(session, "locks", connectionId)).GetProperty("locks").EnumerateArray().Where(l => l.GetProperty("pid").GetInt32() == target.Pid).ToArray();

            Assert.Equal("insert into run_rows (id, v) values (-2, 'activity')", Text(shown, "query"));
            Assert.Equal(["TM (table)", "TX (transaction)"], locks.Select(l => Text(l, "lockType")));
            Assert.All(locks, l => Assert.Equal(JsonValueKind.Null, l.GetProperty("relation").ValueKind));
            Assert.True(await DoneAsync(session, "terminate", connectionId, shown));
        }

        private const string Stored = """
            create table kinds_heap (id number primary key, c clob, v varchar2(100)) lob (c) store as (disable storage in row);
            create index kinds_heap on kinds_heap (v);
            insert into kinds_heap select level, rpad('c', 3000, 'c'), rpad('v', 100, 'v') from dual connect by level <= 500;
            create table kinds_iot (id number primary key, v varchar2(3000)) organization index including id overflow;
            insert into kinds_iot select level, rpad('v', 3000, 'v') from dual connect by level <= 200;
            create type kinds_list as table of varchar2(100);
            /
            create table kinds_nest (id number, l kinds_list) nested table l store as kinds_nest_store;
            insert into kinds_nest select level, kinds_list(rpad('a', 100, 'a')) from dual connect by level <= 2000;
            create table kinds_part (id number, c clob) partition by range (id) (partition p1 values less than (10), partition p2 values less than (maxvalue));
            create index kinds_part_ix on kinds_part (id) local;
            insert into kinds_part select level, null from dual connect by level <= 20;
            create materialized view kinds_mv as select id from kinds_part;
            create global temporary table kinds_temp (x number);
            create table kinds_gone as select * from kinds_part;
            drop table kinds_gone;
            commit;
            begin sys.dbms_stats.gather_table_stats(user, 'KINDS_HEAP'); sys.dbms_stats.gather_table_stats(user, 'KINDS_IOT'); end;
            /
            """;

        [Fact]
        public async Task Table_sizes_add_up_to_what_is_stored_and_are_estimates_without_the_right()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var owner = NewName();
            await _fixture.RunAsSystemAsync($"create user {owner} identified by \"{OracleServerFixture.UserPassword}\" quota unlimited on users;\n"
                + $"grant create session, create table, create type, create materialized view to {owner};\n"
                + $"connect {owner}/\"{OracleServerFixture.UserPassword}\"@//localhost:1521/{_fixture.Service}\n{Stored}\n"
                + string.Concat(new[] { "kinds_heap", "kinds_iot", "kinds_part", "kinds_temp" }.Select(table => $"grant select on {table} to schema_reader;\n")));
            try
            {
                async Task<JsonElement> SizesAsync(object body) => await GetAsync(session, "tableSizes", await _fixture.ConnectAsync(session, body) + $"?database={owner}");
                static string[] Rows(JsonElement sizes) => sizes.GetProperty("tables").EnumerateArray()
                    .Select(t => $"{Text(t, "schema")}.{Text(t, "name")} {t.GetProperty("estimatedRows")} {t.GetProperty("tableBytes")} {t.GetProperty("indexBytes")} {t.GetProperty("totalBytes")}").ToArray();

                var own = await SizesAsync(_fixture.ConnectBody(owner, OracleServerFixture.UserPassword));
                var tables = own.GetProperty("tables").EnumerateArray().ToDictionary(t => Text(t, "name")!);

                Assert.Equal(owner, Text(own, "databaseName"));
                Assert.Equal(["KINDS_HEAP", "KINDS_IOT", "KINDS_MV", "KINDS_NEST", "KINDS_PART", "KINDS_TEMP"], tables.Keys.Order());
                // Nothing is missing and nothing twice: all that the user has, without what is in the recycle bin.
                var stored = await _fixture.ScalarAsync($"select sum(bytes) from dba_segments s where owner = '{owner}' and segment_name not in (select object_name from dba_recyclebin where owner = '{owner}')");
                Assert.Equal(stored, tables.Values.Sum(t => t.GetProperty("totalBytes").GetInt64()));
                Assert.All(tables.Values, t => Assert.Equal(t.GetProperty("totalBytes").GetInt64(), t.GetProperty("tableBytes").GetInt64() + t.GetProperty("indexBytes").GetInt64()));
                // The large values are the table's: 500 of 3,000 characters, in blocks of their own. The index has the table's name.
                Assert.InRange(tables["KINDS_HEAP"].GetProperty("tableBytes").GetInt64(), 500 * 8192, 20_000_000);
                Assert.InRange(tables["KINDS_HEAP"].GetProperty("indexBytes").GetInt64(), 1, 1_000_000);
                Assert.Equal(500, tables["KINDS_HEAP"].GetProperty("estimatedRows").GetInt64());
                Assert.Equal(0, tables["KINDS_IOT"].GetProperty("indexBytes").GetInt64());
                Assert.InRange(tables["KINDS_IOT"].GetProperty("tableBytes").GetInt64(), 200 * 3000, 10_000_000);
                Assert.InRange(tables["KINDS_PART"].GetProperty("indexBytes").GetInt64(), 1, 1_000_000);
                Assert.Equal(0, tables["KINDS_TEMP"].GetProperty("totalBytes").GetInt64());
                Assert.Equal(JsonValueKind.Null, tables["KINDS_NEST"].GetProperty("estimatedRows").ValueKind);
                var totals = own.GetProperty("tables").EnumerateArray().Select(t => t.GetProperty("totalBytes").GetInt64()).ToArray();
                Assert.Equal(totals.OrderDescending(), totals);
                Assert.Equal((false, 0, 0), (own.GetProperty("isEstimate").GetBoolean(), own.GetProperty("unknownTables").GetInt32(), own.GetProperty("lockedTables").GetInt32()));

                Assert.Equal(Rows(own), Rows(await SizesAsync(SystemBody())));

                // May read four of the tables, of which one has no statistics, and the temporary one takes no space.
                var reader = await SizesAsync(_fixture.ConnectBody(OracleServerFixture.ReaderUser, OracleServerFixture.UserPassword));
                var estimates = reader.GetProperty("tables").EnumerateArray().ToDictionary(t => Text(t, "name")!);
                Assert.Equal((true, 1), (reader.GetProperty("isEstimate").GetBoolean(), reader.GetProperty("unknownTables").GetInt32()));
                Assert.Equal(["KINDS_HEAP", "KINDS_IOT", "KINDS_TEMP"], estimates.Keys.Order());
                Assert.Equal(0, estimates["KINDS_TEMP"].GetProperty("totalBytes").GetInt64());
                // Without the large values.
                Assert.InRange(estimates["KINDS_HEAP"].GetProperty("tableBytes").GetInt64(), 8192, 500 * 8192 - 1);
                Assert.InRange(estimates["KINDS_HEAP"].GetProperty("indexBytes").GetInt64(), 8192, 1_000_000);
                Assert.InRange(estimates["KINDS_IOT"].GetProperty("tableBytes").GetInt64(), 8192, 10_000_000);
            }
            finally
            {
                await DropUserAsync(owner);
            }
        }

        // ALL_TABLES gives a table in a cluster the cluster's blocks.
        [Fact]
        public async Task An_estimate_does_not_give_a_table_the_blocks_of_its_cluster()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var name = NewName();
            await _fixture.RunAsSystemAsync($@"create cluster schema_runner.{name}_C (k number) size 8192;
create index schema_runner.{name}_CX on cluster schema_runner.{name}_C;
create table schema_runner.{name} (k number, v varchar2(100)) cluster schema_runner.{name}_C (k);
create index schema_runner.{name}_V on schema_runner.{name} (v);
insert into schema_runner.{name} select level, rpad('v', 100, 'v') from dual connect by level <= 500;
commit;
begin sys.dbms_stats.gather_table_stats('SCHEMA_RUNNER', '{name}'); end;
/
grant select on schema_runner.{name} to schema_reader;");
            try
            {
                var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(OracleServerFixture.ReaderUser, OracleServerFixture.UserPassword));

                var sizes = await GetAsync(session, "tableSizes", connectionId + "?database=SCHEMA_RUNNER");

                Assert.True(sizes.GetProperty("isEstimate").GetBoolean());
                var table = sizes.GetProperty("tables").EnumerateArray().Single(t => Text(t, "name") == name);
                Assert.Equal((500L, 0L), (table.GetProperty("estimatedRows").GetInt64(), table.GetProperty("tableBytes").GetInt64()));
                // Its own index is stored.
                Assert.True(table.GetProperty("indexBytes").GetInt64() > 0);
            }
            finally
            {
                await _fixture.RunAsSystemAsync($"drop table schema_runner.{name} purge;\ndrop cluster schema_runner.{name}_C;");
            }
        }

        [Fact]
        public async Task Table_sizes_do_not_wait_for_a_table_that_another_session_holds_or_makes()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, SystemBody());
            await _fixture.RunAsSystemAsync("create or replace function schema_runner.act_slow return number is begin sys.dbms_session.sleep(4); return 1; end;\n/");
            await WithTableAsync("(id number) segment creation immediate", async table =>
            {
                await using var holder = await OpenAsync();
                await using var maker = await OpenAsync();
                await using var open = holder.Connection.BeginTransaction();
                await holder.RunAsync($"lock table {table} in exclusive mode");
                var making = maker.RunAsync($"create table {table}_NEW as select act_slow() n from dual");
                await WaitForAsync(session, connectionId, maker.Pid, s => Text(s, "waitEvent") == "PL/SQL lock timer");

                var clock = Stopwatch.StartNew();
                var sizes = await GetAsync(session, "tableSizes", connectionId + "?database=SCHEMA_RUNNER");

                Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(3));
                Assert.False(making.IsCompleted);
                Assert.Contains(sizes.GetProperty("tables").EnumerateArray(), t => Text(t, "name") == table);
                await making;
                await _fixture.RunAsSystemAsync($"drop table schema_runner.{table}_NEW purge;");
            });
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleActivityTestsOnFree : OracleActivityTests
    {
        public OracleActivityTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }

        protected override string RootService => "FREE";
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleActivityTestsOnXe : OracleActivityTests
    {
        public OracleActivityTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }

        protected override string RootService => "XE";
    }
}
