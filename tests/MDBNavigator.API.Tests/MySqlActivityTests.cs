using MDBNavigator.API.Tests.Infrastructure;
using MySqlConnector;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Server activity on MySQL and MariaDB (plan 2.10i); mirrors SqlServerActivityTests. Written once, run against both servers.
    // The sessions listed and stopped here are connections each fact opens itself, outside the app, and found by their number
    // (ServerThread), so no other test's session is ever touched. MariaDB's performance_schema is off, as by default.
    public abstract class MySqlActivityTests
    {
        private const string UserPassword = "Activity-user-1";
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

        private readonly MySqlServerFixture _fixture;

        protected MySqlActivityTests(MySqlServerFixture fixture) => _fixture = fixture;

        // A table or a user name of its own, at most 32 characters (MySQL's limit for a user name).
        private static string NewName() => "activity_" + Guid.NewGuid().ToString("N")[..20];

        private async Task<MySqlConnection> OpenAsync(string user = MySqlServerFixture.RootUser, string password = MySqlServerFixture.RootPassword,
            string? application = null)
        {
            var connection = new MySqlConnection(new MySqlConnectionStringBuilder
            {
                Server = _fixture.Host,
                Port = (uint)_fixture.Port,
                UserID = user,
                Password = password,
                Database = MySqlServerFixture.Database,
                Pooling = false,
                ApplicationName = application,
                DefaultCommandTimeout = 120
            }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        private static async Task<object?> RunAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        private static async Task<JsonElement> GetAsync(ApiSession session, string list, string connectionId)
            => await (await session.Client.GetAsync($"/api/serverActivity/{list}/{connectionId}").ShouldBeAsync(HttpStatusCode.OK)).JsonAsync();

        private static JsonElement[] Sessions(JsonElement list) => list.GetProperty("sessions").EnumerateArray().ToArray();

        private static async Task<JsonElement?> FindAsync(ApiSession session, string connectionId, int pid)
            => Sessions(await GetAsync(session, "sessions", connectionId)).Cast<JsonElement?>().SingleOrDefault(s => s!.Value.GetProperty("pid").GetInt32() == pid);

        // A statement sent without waiting for it shows in the list a moment later.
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
                await Task.Delay(100);
            }
        }

        private static bool IsActive(JsonElement session) => session.GetProperty("state").GetString() == "active";

        private static Task<HttpResponseMessage> PostAsync(ApiSession session, string action, string connectionId, JsonElement target)
            => session.Client.PostAsJsonAsync($"/api/serverActivity/{action}/{connectionId}",
                new { pid = target.GetProperty("pid").GetInt32(), sessionKey = target.GetProperty("sessionKey").GetString() });

        private static Task<HttpResponseMessage> CancelAsync(ApiSession session, string connectionId, JsonElement target)
            => PostAsync(session, "cancel", connectionId, target);

        private static Task<HttpResponseMessage> TerminateAsync(ApiSession session, string connectionId, JsonElement target)
            => PostAsync(session, "terminate", connectionId, target);

        private static async Task<bool> DoneAsync(Task<HttpResponseMessage> request)
            => (await (await request.ShouldBeAsync(HttpStatusCode.OK)).JsonAsync()).GetProperty("done").GetBoolean();

        private static int[] BlockedBy(JsonElement session) => session.GetProperty("blockedBy").EnumerateArray().Select(id => id.GetInt32()).ToArray();

        // A SLEEP stopped with KILL QUERY: MySQL ends it early with 1, MariaDB with an error (measured).
        private async Task StoppedAsync(Task<object?> sleeping)
        {
            if (_fixture.IsMariaDb)
            {
                var error = await Assert.ThrowsAsync<MySqlException>(() => sleeping);
                Assert.Equal(MySqlErrorCode.QueryInterrupted, error.ErrorCode);
            }
            else
            {
                Assert.Equal(1L, Convert.ToInt64(await sleeping));
            }
        }

        // A user of its own with these privileges, dropped at the end. Dropping a user leaves the app's pooled connection open,
        // which is harmless: the facts find sessions by number.
        private async Task WithUserAsync(string grants, Func<string, Task> action)
        {
            var user = NewName();
            await _fixture.RunScriptAsync($"CREATE USER '{user}'@'%' IDENTIFIED BY '{UserPassword}'; {grants.Replace("{user}", $"'{user}'@'%'")}");
            try
            {
                await action(user);
            }
            finally
            {
                await _fixture.RunScriptAsync($"DROP USER '{user}'@'%';");
            }
        }

        // A table of its own in the database smoke, dropped at the end.
        private async Task WithTableAsync(string columns, string? rows, Func<string, Task> action)
        {
            var name = NewName();
            await _fixture.RunScriptAsync($"CREATE TABLE {name} ({columns}); {rows?.Replace("{table}", name)}");
            try
            {
                await action(name);
            }
            finally
            {
                await _fixture.RunScriptAsync($"DROP TABLE IF EXISTS {name};");
            }
        }

        [Fact]
        public async Task Sessions_lists_a_running_statement_and_Cancel_stops_only_that_statement()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            await using var sleeper = await OpenAsync(application: name);
            var running = RunAsync(sleeper, "SELECT SLEEP(30)");

            // The statement is listed a moment before the server says what it waits for.
            var found = await WaitForAsync(session, connectionId, sleeper.ServerThread, s => IsActive(s) && s.GetProperty("waitEvent").GetString() == "User sleep");

            Assert.Equal("SELECT SLEEP(30)", found.GetProperty("query").GetString());
            Assert.Equal("smoke", found.GetProperty("database").GetString());
            Assert.Equal("root", found.GetProperty("userName").GetString());
            // The program name a client sends, which MariaDB shows only with performance_schema on.
            Assert.Equal(_fixture.IsMariaDb ? null : name, found.GetProperty("applicationName").GetString());
            Assert.Matches("^[0-9a-f]{32}$", found.GetProperty("sessionKey").GetString());
            Assert.Equal(JsonValueKind.Null, found.GetProperty("transactionSeconds").ValueKind);
            Assert.InRange(found.GetProperty("querySeconds").GetInt64(), 0, 30);
            Assert.Empty(BlockedBy(found));

            var all = await GetAsync(session, "sessions", connectionId);
            Assert.Equal(JsonValueKind.Null, all.GetProperty("missingPermission").ValueKind);
            // Not the request's own connection, which would always show itself reading the list.
            Assert.DoesNotContain(Sessions(all), s => (s.GetProperty("query").GetString() ?? "").Contains("INNODB_TRX"));

            Assert.True(await DoneAsync(CancelAsync(session, connectionId, found)));

            await StoppedAsync(running);
            // The session goes on.
            Assert.Equal(1L, Convert.ToInt64(await RunAsync(sleeper, "SELECT 1")));
            var idle = await WaitForAsync(session, connectionId, sleeper.ServerThread, s => s.GetProperty("state").GetString() == "idle");
            Assert.Equal(JsonValueKind.Null, idle.GetProperty("query").ValueKind);
        }

        [Fact]
        public async Task Terminate_ends_the_session_and_a_second_time_does_nothing()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var sleeper = await OpenAsync();
            // Read before the session is ended: a broken connection no longer says its number.
            var pid = sleeper.ServerThread;
            var running = RunAsync(sleeper, "SELECT SLEEP(30)");
            var found = await WaitForAsync(session, connectionId, pid, IsActive);

            Assert.True(await DoneAsync(TerminateAsync(session, connectionId, found)));

            await Assert.ThrowsAnyAsync<Exception>(() => running);
            var deadline = DateTime.UtcNow + Timeout;
            while (await FindAsync(session, connectionId, pid) is not null)
            {
                Assert.True(DateTime.UtcNow < deadline, "The ended session stayed in the list.");
                await Task.Delay(100);
            }
            Assert.False(await DoneAsync(TerminateAsync(session, connectionId, found)));
            Assert.False(await DoneAsync(CancelAsync(session, connectionId, found)));
        }

        // KILL knows only the number, which starts again after a restart and can name a session of another server behind the same
        // address: the key from the list says which session is meant.
        [Fact]
        public async Task Nothing_is_stopped_without_the_key_from_the_list()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await using var target = await OpenAsync();
            await using var other = await OpenAsync();
            var running = RunAsync(target, "SELECT SLEEP(5)");
            var shown = await WaitForAsync(session, connectionId, target.ServerThread, IsActive);
            var otherKey = (await WaitForAsync(session, connectionId, other.ServerThread, _ => true)).GetProperty("sessionKey").GetString();

            foreach (var action in new[] { "cancel", "terminate" })
            {
                var response = await session.Client.PostAsJsonAsync($"/api/serverActivity/{action}/{connectionId}", new { pid = target.ServerThread })
                    .ShouldBeAsync(HttpStatusCode.BadRequest);
                Assert.StartsWith("SessionKey is required", await response.ErrorMessageAsync());
                Assert.False(await DoneAsync(session.Client.PostAsJsonAsync($"/api/serverActivity/{action}/{connectionId}",
                    new { pid = target.ServerThread, sessionKey = new string('0', 32) })));
                Assert.False(await DoneAsync(session.Client.PostAsJsonAsync($"/api/serverActivity/{action}/{connectionId}",
                    new { pid = target.ServerThread, sessionKey = otherKey })));
            }

            // The statement ran to its end, and the session is still there.
            Assert.Equal(0L, Convert.ToInt64(await running));
            Assert.Equal(1L, Convert.ToInt64(await RunAsync(target, "SELECT 1")));
            Assert.Equal(shown.GetProperty("sessionKey").GetString(), (await FindAsync(session, connectionId, target.ServerThread))?.GetProperty("sessionKey").GetString());
        }

        [Fact]
        public async Task Sessions_says_who_waits_for_whose_row()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await WithTableAsync("id int NOT NULL PRIMARY KEY, v int NULL", "INSERT INTO {table} VALUES (1, 1);", async table =>
            {
                await using var holder = await OpenAsync();
                await using var waiter = await OpenAsync();
                await using var locker = await OpenAsync();
                await RunAsync(holder, $"START TRANSACTION; UPDATE {table} SET v = 2 WHERE id = 1; SELECT GET_LOCK('{table}', 0);");
                var waiting = RunAsync(waiter, $"UPDATE {table} SET v = 3 WHERE id = 1");
                var lockWaiting = RunAsync(locker, $"SELECT GET_LOCK('{table}', 30)");

                var blocked = await WaitForAsync(session, connectionId, waiter.ServerThread, s => BlockedBy(s).Length > 0);
                var userLock = await WaitForAsync(session, connectionId, locker.ServerThread, s => s.GetProperty("waitEvent").GetString() == "User lock");
                var held = (await FindAsync(session, connectionId, holder.ServerThread))!.Value;

                Assert.Equal([holder.ServerThread], BlockedBy(blocked));
                Assert.Equal("active", blocked.GetProperty("state").GetString());
                Assert.Equal("InnoDB lock wait", blocked.GetProperty("waitEvent").GetString());
                Assert.Equal(JsonValueKind.Number, blocked.GetProperty("transactionSeconds").ValueKind);
                // Only InnoDB's waits name the session waited for.
                Assert.Empty(BlockedBy(userLock));
                Assert.Equal("idle in transaction", held.GetProperty("state").GetString());
                Assert.Equal(JsonValueKind.Number, held.GetProperty("transactionSeconds").ValueKind);
                // The server keeps no statement of an idle session.
                Assert.Equal(JsonValueKind.Null, held.GetProperty("query").ValueKind);
                Assert.Empty(BlockedBy(held));

                // Ending the holder lets both go on.
                Assert.True(await DoneAsync(TerminateAsync(session, connectionId, held)));
                await waiting;
                Assert.Equal(1L, Convert.ToInt64(await lockWaiting));
                await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(holder, "SELECT 1"));
            });
        }

        [Fact]
        public async Task Locks_lists_each_kind_once_and_the_waiting_ones_first()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await WithTableAsync("id int NOT NULL PRIMARY KEY, v int NULL", "INSERT INTO {table} VALUES (1, 1), (2, 1), (3, 1);", async table =>
            {
                await using var holder = await OpenAsync();
                await using var waiter = await OpenAsync();
                await RunAsync(holder, $"START TRANSACTION; UPDATE {table} SET v = 2;");
                var waiting = RunAsync(waiter, $"UPDATE {table} SET v = 3 WHERE id = 1");
                await WaitForAsync(session, connectionId, waiter.ServerThread, s => BlockedBy(s).Length > 0);

                var body = await GetAsync(session, "locks", connectionId);
                var locks = body.GetProperty("locks").EnumerateArray().ToArray();

                string[] Of(MySqlConnection connection) => locks
                    .Where(l => l.GetProperty("pid").GetInt32() == connection.ServerThread && l.GetProperty("relation").GetString() == table)
                    .Select(l => $"{l.GetProperty("lockType").GetString()} {l.GetProperty("mode").GetString()} {l.GetProperty("granted").GetBoolean()}").ToArray();
                Assert.All(locks.Where(l => l.GetProperty("relation").GetString() == table), l => Assert.Equal("smoke", l.GetProperty("database").GetString()));
                if (_fixture.IsMariaDb)
                {
                    // Only the lock waited for, and the one it waits for.
                    Assert.True(body.GetProperty("onlyWaitedFor").GetBoolean());
                    Assert.Equal(["RECORD X True"], Of(holder));
                    Assert.Equal(["RECORD X False"], Of(waiter));
                }
                else
                {
                    // Three rows and the end of the index, under REPEATABLE READ; and the table's metadata lock.
                    Assert.False(body.GetProperty("onlyWaitedFor").GetBoolean());
                    Assert.Equal(["METADATA TABLE SHARED_WRITE True", "RECORD (4) X True", "TABLE IX True"], Of(holder));
                    Assert.Contains("RECORD X,REC_NOT_GAP False", Of(waiter));
                }
                var granted = locks.Select(l => l.GetProperty("granted").GetBoolean()).ToArray();
                Assert.Equal(granted.Order(), granted);

                await RunAsync(holder, "ROLLBACK");
                await waiting;
            });
        }

        // An ALTER that waits for a reader's transaction makes every later query of the table wait too. The lists must answer
        // meanwhile.
        [Fact]
        public async Task A_waiting_ALTER_is_shown_and_the_lists_do_not_wait_for_it()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await WithTableAsync("id int NOT NULL PRIMARY KEY", null, async table =>
            {
                await using var reader = await OpenAsync();
                await using var changer = await OpenAsync();
                await using var later = await OpenAsync();
                await RunAsync(reader, $"START TRANSACTION; SELECT COUNT(*) FROM {table};");
                var changing = RunAsync(changer, $"ALTER TABLE {table} ADD COLUMN note int NULL");
                await WaitForAsync(session, connectionId, changer.ServerThread, s => s.GetProperty("waitEvent").GetString() == "Waiting for table metadata lock");
                var queued = RunAsync(later, $"SELECT COUNT(*) FROM {table}");

                var behind = await WaitForAsync(session, connectionId, later.ServerThread, s => s.GetProperty("waitEvent").GetString() == "Waiting for table metadata lock");
                var clock = Stopwatch.StartNew();
                var sizes = await GetAsync(session, "tableSizes", connectionId + "?database=smoke");
                var body = await GetAsync(session, "locks", connectionId);

                Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
                // Metadata waits name nobody: only InnoDB's do.
                Assert.Empty(BlockedBy(behind));
                Assert.Contains(sizes.GetProperty("tables").EnumerateArray(), t => t.GetProperty("name").GetString() == table);
                Assert.Equal(0, sizes.GetProperty("lockedTables").GetInt32());
                var locks = body.GetProperty("locks").EnumerateArray().ToArray();
                if (_fixture.IsMariaDb)
                {
                    // InnoDB has no row lock here, and MariaDB lists no others.
                    Assert.DoesNotContain(locks, l => l.GetProperty("relation").GetString() == table);
                }
                else
                {
                    Assert.Contains(locks, l => l.GetProperty("pid").GetInt32() == changer.ServerThread && l.GetProperty("relation").GetString() == table
                        && l.GetProperty("lockType").GetString() == "METADATA TABLE" && l.GetProperty("mode").GetString() == "EXCLUSIVE"
                        && !l.GetProperty("granted").GetBoolean());
                    Assert.Contains(locks, l => l.GetProperty("pid").GetInt32() == reader.ServerThread && l.GetProperty("relation").GetString() == table
                        && l.GetProperty("mode").GetString() == "SHARED_READ" && l.GetProperty("granted").GetBoolean());
                }

                await RunAsync(reader, "COMMIT");
                await changing;
                await queued;
            });
        }

        // MariaDB opens every table for its sizes and would wait for one that CREATE TABLE ... SELECT is still making (for a day,
        // by default); MySQL doesn't list such a table at all (measured).
        [Fact]
        public async Task Table_sizes_does_not_wait_for_a_table_another_session_creates()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            var name = NewName();
            await using var creator = await OpenAsync();
            var creating = RunAsync(creator, $"CREATE TABLE {name} AS SELECT SLEEP(6) AS s");
            try
            {
                await WaitForAsync(session, connectionId, creator.ServerThread, s => s.GetProperty("waitEvent").GetString() == "User sleep");

                var clock = Stopwatch.StartNew();
                var sizes = await GetAsync(session, "tableSizes", connectionId + "?database=smoke");

                Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(3));
                Assert.Equal(_fixture.IsMariaDb ? 1 : 0, sizes.GetProperty("lockedTables").GetInt32());
                Assert.DoesNotContain(sizes.GetProperty("tables").EnumerateArray(), t => t.GetProperty("name").GetString() == name);
                Assert.Contains(sizes.GetProperty("tables").EnumerateArray(), t => t.GetProperty("name").GetString() == "smoke_items");
            }
            finally
            {
                await creating;
                await _fixture.RunScriptAsync($"DROP TABLE IF EXISTS {name};");
            }
        }

        [Fact]
        public async Task Table_sizes_lists_the_databases_tables_largest_first_with_fresh_numbers()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await WithTableAsync("id int NOT NULL AUTO_INCREMENT PRIMARY KEY, s char(100) NOT NULL, KEY ix (s)", null, async table =>
            {
                // MySQL keeps what it read here for a day by default (information_schema_stats_expiry); the list must not.
                await _fixture.ScalarAsync($"SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = 'smoke' AND TABLE_NAME = '{table}' AND TABLE_ROWS >= 0");
                await _fixture.RunScriptAsync($"INSERT INTO {table} (s) SELECT 'x' FROM information_schema.COLUMNS a CROSS JOIN information_schema.COLUMNS b LIMIT 20000;");

                var body = await GetAsync(session, "tableSizes", connectionId + "?database=smoke");

                Assert.Equal("smoke", body.GetProperty("databaseName").GetString());
                Assert.Equal(0, body.GetProperty("lockedTables").GetInt32());
                var tables = body.GetProperty("tables").EnumerateArray().ToArray();
                var listed = Assert.Single(tables, t => t.GetProperty("name").GetString() == table);
                Assert.Equal("smoke", listed.GetProperty("schema").GetString());
                // An estimate (measured: 19,970 on MySQL, 20,000 on MariaDB).
                Assert.InRange(listed.GetProperty("estimatedRows").GetInt64(), 10_000, 30_000);
                Assert.All(tables, t => Assert.Equal(t.GetProperty("totalBytes").GetInt64(), t.GetProperty("tableBytes").GetInt64() + t.GetProperty("indexBytes").GetInt64()));
                var totals = tables.Select(t => t.GetProperty("totalBytes").GetInt64()).ToArray();
                Assert.Equal(totals.OrderByDescending(x => x), totals);
                var names = tables.Select(t => t.GetProperty("name").GetString()).ToArray();
                Assert.Contains("smoke_items", names);
                Assert.Contains("Mixed `Case`", names);
                // Tables only, of this database only.
                Assert.DoesNotContain("smoke_items_view", names);
                Assert.DoesNotContain("ref_t", names);
                Assert.All(tables, t => Assert.Equal("smoke", t.GetProperty("schema").GetString()));
                if (_fixture.IsMariaDb)
                {
                    // A table with history is a table; a sequence isn't.
                    Assert.Contains("schema_versioned", names);
                    Assert.DoesNotContain("schema_numbers", names);
                }
            });
        }

        // The rollback of a long transaction takes as long as its changes did. Meanwhile the session is still there, and it ends
        // by itself: asking again is no error.
        [Fact]
        public async Task An_ended_session_is_listed_while_it_rolls_back()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session);
            await WithTableAsync("id int NOT NULL AUTO_INCREMENT PRIMARY KEY, s char(100) NOT NULL",
                "INSERT INTO {table} (s) SELECT 'x' FROM information_schema.COLUMNS a CROSS JOIN information_schema.COLUMNS b LIMIT 200000;", async table =>
            {
                await using var writer = await OpenAsync();
                await RunAsync(writer, $"START TRANSACTION; UPDATE {table} SET s = 'y';");
                var shown = (await FindAsync(session, connectionId, writer.ServerThread))!.Value;
                Assert.Equal("idle in transaction", shown.GetProperty("state").GetString());

                Assert.True(await DoneAsync(TerminateAsync(session, connectionId, shown)));

                var rolling = await WaitForAsync(session, connectionId, writer.ServerThread, s => s.GetProperty("state").GetString() == "rolling back");
                // MySQL answers KILL for such a session with "Unknown thread id"; it is listed, so it is being ended.
                Assert.True(await DoneAsync(TerminateAsync(session, connectionId, rolling)));
                Assert.True(await DoneAsync(CancelAsync(session, connectionId, rolling)));
            });
        }

        [Fact]
        public async Task A_user_without_PROCESS_sees_only_their_own_sessions()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            await WithUserAsync("GRANT SELECT ON smoke.* TO {user};", async user =>
            {
                var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(user, UserPassword));

                // Alone: MySQL checks the privilege only when it has some session to look up (measured), and must still be asked.
                var alone = await GetAsync(session, "sessions", connectionId);
                Assert.Empty(Sessions(alone));
                Assert.Equal("PROCESS", alone.GetProperty("missingPermission").GetString());

                await using var own = await OpenAsync(user, UserPassword);
                await using var root = await OpenAsync();
                var running = RunAsync(own, "SELECT SLEEP(30)");
                var mine = await WaitForAsync(session, connectionId, own.ServerThread, IsActive);
                var list = await GetAsync(session, "sessions", connectionId);

                Assert.Equal("PROCESS", list.GetProperty("missingPermission").GetString());
                Assert.DoesNotContain(Sessions(list), s => s.GetProperty("pid").GetInt32() == root.ServerThread);
                Assert.All(Sessions(list), s => Assert.Equal(user, s.GetProperty("userName").GetString()));
                // Without transactions: they need PROCESS.
                Assert.Equal(JsonValueKind.Null, mine.GetProperty("transactionSeconds").ValueKind);
                // A user may stop their own sessions.
                Assert.True(await DoneAsync(CancelAsync(session, connectionId, mine)));
                await StoppedAsync(running);

                var locks = await session.Client.GetAsync($"/api/serverActivity/locks/{connectionId}").ShouldBeAsync(HttpStatusCode.BadRequest);
                var message = await locks.ErrorMessageAsync();
                if (_fixture.IsMariaDb)
                {
                    Assert.Equal("Error 1227 (42000): Access denied; you need (at least one of) the PROCESS privilege(s) for this operation", message);
                }
                else
                {
                    Assert.StartsWith($"Error 1142 (42000): SELECT command denied to user '{user}'@'", message);
                    Assert.EndsWith("' for table 'data_locks'", message);
                }
                var sizes = await GetAsync(session, "tableSizes", connectionId + "?database=smoke");
                Assert.Contains(sizes.GetProperty("tables").EnumerateArray(), t => t.GetProperty("name").GetString() == "smoke_items");
            });
        }

        // Seeing the sessions and ending them are two privileges.
        [Fact]
        public async Task A_user_who_may_not_end_sessions_gets_the_servers_refusal()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            await using var target = await OpenAsync();
            await WithUserAsync("GRANT PROCESS ON *.* TO {user}; GRANT SELECT ON smoke.* TO {user};", async user =>
            {
                var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(user, UserPassword));
                var shown = await WaitForAsync(session, connectionId, target.ServerThread, _ => true);
                Assert.Equal(JsonValueKind.Null, (await GetAsync(session, "sessions", connectionId)).GetProperty("missingPermission").ValueKind);

                foreach (var action in new[] { "cancel", "terminate" })
                {
                    var response = await PostAsync(session, action, connectionId, shown).ShouldBeAsync(HttpStatusCode.BadRequest);
                    Assert.Equal($"Error 1095 (HY000): You are not owner of thread {target.ServerThread}", await response.ErrorMessageAsync());
                }

                await Task.Delay(200);
                Assert.Equal(1L, Convert.ToInt64(await RunAsync(target, "SELECT 1")));
            });
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlActivityTestsOnMySql : MySqlActivityTests
    {
        public MySqlActivityTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlActivityTestsOnMariaDb : MySqlActivityTests
    {
        public MySqlActivityTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
