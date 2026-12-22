using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.MySql;
using MySqlConnector;
using System.Data.Common;
using System.Diagnostics;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // Parts of MySqlQueryRunner the hub can't show: the command timeout (a setting the API's fixtures don't vary), a consumer that
    // leaves the stream half way, a statement that the server doesn't stop, and the words of MySqlBuiltIns. They use the provider
    // directly against the fixture's server; mirrors SqlServerRunnerTests. Written once, run against both servers.
    public abstract class MySqlRunnerTests
    {
        private const string GaveUp = "The server didn't stop the statement within 10 seconds, so its connection was given up. "
            + "The server may go on with the statement, and what it changes may stay.";

        // What a stored function with a built-in function's name returns, if the server calls it.
        private const int Marker = 424242;

        private readonly MySqlServerFixture _fixture;

        protected MySqlRunnerTests(MySqlServerFixture fixture) => _fixture = fixture;

        [Fact]
        public async Task A_command_timeout_fails_the_statement()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var client = await ConnectAsync(MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword);

            var clock = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<DbException>(async () =>
            {
                await foreach (var _ in client.Queries.StreamQuery(
                    "select count(*) from big a, big b, big c where a.id + b.id + c.id = 0", 100, commandTimeoutSeconds: 1))
                {
                }
            });

            // The driver sends KILL QUERY, and closes the connection 2 seconds later if that didn't help.
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));
        }

        // A consumer that stops reading (QueryExecution does when the run is stopped or a limit is hit) disposes the enumerator.
        // The statement must end then, and the transaction the first batch left open must be rolled back.
        [Fact]
        public async Task A_caller_that_leaves_in_the_middle_of_a_result_ends_the_statement_and_rolls_back()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            var clock = new Stopwatch();
            await using (var client = await ConnectAsync(MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword))
            {
                var script = "start transaction; insert into written values (401); select a.id from big a, big b";
                var items = client.Queries.StreamQuery(script, 10).GetAsyncEnumerator();
                while (await items.MoveNextAsync() && items.Current is not QueryBatch)
                {
                }
                Assert.IsType<QueryBatch>(items.Current);

                clock.Start();
                await items.DisposeAsync();
                clock.Stop();
            }

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), clock.Elapsed.ToString());
            Assert.Equal(0, await _fixture.ScalarAsync($"select count(*) from {MySqlServerFixture.RunDatabase}.written where id = 401"));
        }

        // slow() is root's, so run_writer can't end what runs inside it: the run gives up after 10 seconds. Its connection must not
        // go back to the pool while the server works on it, or the next user of the pool would be handed a busy connection.
        [Fact]
        public async Task A_statement_that_did_not_stop_does_not_reach_the_pool()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            using var cancellation = new CancellationTokenSource();
            ChangesKeptException? kept = null;
            long sessionId = 0;

            var client = await ConnectAsync(MySqlServerFixture.WriterUser, MySqlServerFixture.WriterPassword);
            var run = Task.Run(async () =>
            {
                try
                {
                    await foreach (var item in client.Queries.StreamQuery("select connection_id(); start transaction; insert into written values (402); call slow(13)", 10, ct: cancellation.Token))
                    {
                        if (item is QueryBatch { Rows.Count: > 0 } first && sessionId == 0)
                        {
                            sessionId = Convert.ToInt64(first.Rows[0][0]);
                        }
                    }
                }
                catch (ChangesKeptException ex)
                {
                    kept = ex;
                }
            });
            await Task.Delay(TimeSpan.FromSeconds(0.5));
            await cancellation.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(30));
            // At once: the connection is closed in the background, when the server is done.
            await client.DisposeAsync();

            Assert.NotNull(kept);
            Assert.Equal(GaveUp, kept.Message);
            // Another client with the same settings, while the procedure goes on.
            await using (var other = await ConnectAsync(MySqlServerFixture.WriterUser, MySqlServerFixture.WriterPassword))
            {
                var answer = new List<object?[]>();
                await foreach (var item in other.Queries.StreamQuery("select 41 + id from big where id = 1", 10))
                {
                    if (item is QueryBatch batch)
                    {
                        answer.AddRange(batch.Rows);
                    }
                }
                Assert.Equal("42", Convert.ToString(Assert.Single(answer)[0]));
            }

            Assert.True(await _fixture.NothingRunsAsync(MySqlServerFixture.WriterUser, TimeSpan.FromSeconds(15)), "The procedure is still running.");
            // The session is reset when the server is done, a moment after its statement ended: the open transaction is rolled back then.
            Assert.NotEqual(0, sessionId);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (await _fixture.OpenTransactionsAsync(sessionId) != 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }
            Assert.Equal(0, await _fixture.OpenTransactionsAsync(sessionId));
            Assert.Equal(0, await _fixture.ScalarAsync($"select count(*) from {MySqlServerFixture.RunDatabase}.written where id = 402"));
        }

        // The driver reports a connection that breaks in the middle of a result as an IOException, which the run would take for a
        // fault of the app. The runner turns it into a DbException, an expected failure with a message for the user.
        [Fact]
        public async Task A_connection_lost_in_the_middle_of_a_result_is_a_DbException_not_an_IOException()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var client = await ConnectAsync(MySqlServerFixture.WriterUser, MySqlServerFixture.WriterPassword);
            long sessionId = 0;
            var killed = false;
            DbException? lost = null;

            try
            {
                // 10^9 rows: the server is still sending when its session is ended.
                await foreach (var item in client.Queries.StreamQuery("select connection_id(); select a.id from big a, big b, big c", 10))
                {
                    if (item is not QueryBatch batch)
                    {
                        continue;
                    }
                    if (sessionId == 0)
                    {
                        sessionId = Convert.ToInt64(batch.Rows[0][0]);
                    }
                    else if (!killed)
                    {
                        killed = true;
                        // KILL as root, from outside the run. ScalarAsync reads nothing from it.
                        await _fixture.ScalarAsync($"kill {sessionId}");
                    }
                }
                Assert.Fail("The run ended without an error.");
            }
            catch (DbException ex)
            {
                lost = ex;
            }

            Assert.True(killed);
            Assert.NotNull(lost);
        }

        // The row limit stops a statement only when every function in it is the server's own, and that is decided by this list:
        // a word that is on it although a stored function could take its place would let a function's writes be undone without a
        // word. So each word is tried on the server: a function of that name, made in the database of the test, must never be the
        // one that runs. The words that fail are collected and shown together.
        [Fact]
        public async Task The_words_of_MySqlBuiltIns_mean_the_servers_own()
        {
            const string words = "run_words";
            // AllowZeroDateTime: some of the words give dates the driver can't make a DateTime of (the value is only compared with the marker).
            var failures = new List<string>();
            await using var connection = new MySqlConnection($"Server={_fixture.Host};Port={_fixture.Port};User ID={MySqlServerFixture.RootUser};Password={MySqlServerFixture.RootPassword};Pooling=false;AllowZeroDateTime=true");
            await connection.OpenAsync();

            async Task<(object? Value, int Error)> TryAsync(string sql)
            {
                try
                {
                    await using var command = new MySqlCommand(sql, connection);
                    return (await command.ExecuteScalarAsync(), 0);
                }
                catch (MySqlException ex)
                {
                    return (null, ex.Number);
                }
            }

            await TryAsync($"drop database if exists {words}");
            Assert.Equal(0, (await TryAsync($"create database {words}")).Error);
            try
            {
                Assert.Equal(0, (await TryAsync($"use {words}")).Error);

                // A word that no function can have without quotes: the server refuses the name, with a blank before the bracket too.
                foreach (var word in MySqlBuiltIns.Reserved.Order())
                {
                    foreach (var blank in new[] { "", " " })
                    {
                        var made = await TryAsync($"create function {word}{blank}(x int) returns int deterministic return {Marker}");
                        if (made.Error != 1064)
                        {
                            failures.Add($"{word}{blank}(: a function of that name was {(made.Error == 0 ? "made" : "refused with " + made.Error)}");
                            await TryAsync($"drop function if exists `{word}`");
                        }
                    }
                }

                // A word of the server's own: made with quotes, and then it must never run, with any number of arguments.
                foreach (var word in MySqlBuiltIns.Functions.Order())
                {
                    var made = await TryAsync($"create function `{words}`.`{word}`(x int) returns int deterministic return {Marker}");
                    if (made.Error != 0)
                    {
                        failures.Add($"{word}: the function could not be made ({made.Error})");
                        continue;
                    }
                    foreach (var arguments in new[] { "", "1", "1, 2", "1, 2, 3" })
                    {
                        var (value, error) = await TryAsync($"select {word}({arguments})");
                        if (error is 1305 or 1318 || (value is not null && Convert.ToString(value) == Marker.ToString()))
                        {
                            failures.Add($"{word}({arguments}): the stored function was called ({(error == 0 ? "returned " + Marker : "error " + error)})");
                        }
                    }
                }
            }
            finally
            {
                await TryAsync($"drop database if exists {words}");
            }

            Assert.Empty(failures);
        }

        // After a stop at the row limit MySQL has dropped the warnings, and MariaDB has those of rows nobody saw: none are asked for.
        [Fact]
        public async Task A_statement_stopped_at_the_row_limit_has_no_warnings()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var client = await ConnectAsync(MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword);
            var notices = new List<QueryNotice>();

            var stopped = false;
            await foreach (var item in client.Queries.StreamQuery("select a.id / 0 from big a, big b; select 1", 100, maxRowsPerResultSet: 10, onNotice: notices.Add))
            {
                // The statement is really stopped, not read to its end: otherwise the warnings are asked for, and this fails for the wrong reason.
                if (item is QueryBatch { IsLastBatch: true, Truncated: true } batch)
                {
                    Assert.False(batch.SkippingRest);
                    stopped = true;
                }
            }

            Assert.True(stopped);
            Assert.Empty(notices);
        }

        // A statement bigger than the server takes isn't sent (MySqlQueryRunner.TooLarge). Sent, it ended in the driver's "Error
        // submitting 5MB packet", the server's error 1153, a lost connection, or, behind WSL's relay for Docker Desktop's ports, a
        // write that waited for ever: this fact hung about every second run of the suite that way. Over TLS, as the app connects.
        [Fact]
        public async Task A_statement_over_max_allowed_packet_is_refused_before_it_is_sent()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            var before = await _fixture.ScalarAsync("select @@global.max_allowed_packet");
            try
            {
                await _fixture.ScalarAsync("set global max_allowed_packet = 1048576");
                // In a database of its own: that is another pool, so the connection is new and reads the server's limit as it is now.
                await using var client = await ConnectAsync(MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword, "mysql");

                // WaitAsync: a run that hangs fails the fact instead of the whole suite.
                var error = await Assert.ThrowsAnyAsync<DbException>(
                    () => ReadAllAsync(client.Queries, $"select 1; select '{new string('x', 5 * 1024 * 1024)}'").WaitAsync(TimeSpan.FromSeconds(30)));

                var refused = Assert.IsType<MySqlStatementException>(error);
                Assert.Equal(MySqlQueryRunner.PacketTooLarge, refused.Number);
                Assert.Equal(1, refused.Statement.Line);
                Assert.Equal("Error 2020 (HY000): Got packet bigger than 'max_allowed_packet' bytes: the statement has 5,242,890 bytes, "
                    + "the server takes 1,048,576. It wasn't sent.", new MySqlErrorDescriber().Describe(error));
                // Nothing of it reached the server, so the connection is as good as before.
                Assert.Equal("42", Convert.ToString(Assert.Single(await RowsAsync(client.Queries, "select 41 + 1"))[0]));
            }
            finally
            {
                await _fixture.ScalarAsync($"set global max_allowed_packet = {before}");
            }
        }

        // The way that made the run above wait for ever, made on purpose: after the server has closed its end, something in between
        // keeps the app's end open and stops reading. Without the check the driver's write never ends.
        [Fact]
        public async Task A_statement_over_max_allowed_packet_doesnt_wait_on_a_way_that_stops_reading()
        {
            var before = await _fixture.ScalarAsync("select @@global.max_allowed_packet");
            try
            {
                await _fixture.ScalarAsync("set global max_allowed_packet = 1048576");
                using var proxy = new MySqlStallingProxy(_fixture.Host, _fixture.Port, limit: 512 * 1024);
                var source = ProxySource(proxy.Port);
                await using var connection = await source.OpenConnectionAsync();
                var runner = new MySqlQueryRunner(connection, source, MySqlServerInfo.Parse(connection.ServerVersion));

                var error = await Assert.ThrowsAnyAsync<DbException>(
                    () => DrainAsync(runner, $"select '{new string('x', 5 * 1024 * 1024)}'", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));

                Assert.Equal(MySqlQueryRunner.PacketTooLarge, Assert.IsType<MySqlStatementException>(error).Number);
                Assert.False(proxy.Stalled.IsCompleted);
            }
            finally
            {
                await _fixture.ScalarAsync($"set global max_allowed_packet = {before}");
            }
        }

        private static async Task ReadAllAsync(IQueryRunner runner, string script)
        {
            await foreach (var _ in runner.StreamQuery(script, 100))
            {
            }
        }

        private static async Task<List<object?[]>> RowsAsync(IQueryRunner runner, string script)
        {
            var rows = new List<object?[]>();
            await foreach (var item in runner.StreamQuery(script, 100))
            {
                if (item is QueryBatch batch)
                {
                    rows.AddRange(batch.Rows);
                }
            }
            return rows;
        }

        // After a statement without rows the driver asks for the warnings, while its reader closes; after a result set the app does.
        [Theory]
        [InlineData("drop table if exists nope; select 5")]
        [InlineData("select 1/0; select 5")]
        public async Task Stop_works_while_the_warnings_are_asked_for(string script)
        {
            using var proxy = new MySqlWarningsProxy(_fixture.Host, _fixture.Port, cut: false);
            var source = ProxySource(proxy.Port);
            await using var connection = await source.OpenConnectionAsync();
            var runner = new MySqlQueryRunner(connection, source, MySqlServerInfo.Parse(connection.ServerVersion));
            using var stop = new CancellationTokenSource();

            var run = DrainAsync(runner, script, stop.Token);
            await proxy.Asked.WaitAsync(TimeSpan.FromSeconds(30));
            await stop.CancelAsync();

            // After 1.5 seconds the app ends the session. Without that the run would wait until it gives up, after 10 seconds.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Null(runner.StillBusy);
        }

        [Theory]
        [InlineData("drop table if exists nope; select 5")]
        [InlineData("select 1/0; select 5")]
        public async Task A_connection_lost_while_the_warnings_are_asked_for_fails_the_next_statement(string script)
        {
            using var proxy = new MySqlWarningsProxy(_fixture.Host, _fixture.Port, cut: true);
            var source = ProxySource(proxy.Port);
            await using var connection = await source.OpenConnectionAsync();
            var runner = new MySqlQueryRunner(connection, source, MySqlServerInfo.Parse(connection.ServerVersion));
            var finished = new List<int>();

            await Assert.ThrowsAsync<MySqlConnectionLostException>(() => DrainAsync(runner, script, CancellationToken.None, finished));

            Assert.Equal([0], finished);
        }

        // Without TLS, so that the proxy can read it. The password then needs the server's public key.
        private static MySqlDataSource ProxySource(int port) => new MySqlDataSourceBuilder(
            $"Server=127.0.0.1;Port={port};User ID={MySqlServerFixture.RootUser};Password={MySqlServerFixture.RootPassword};"
            + $"Database={MySqlServerFixture.Database};SslMode=None;AllowPublicKeyRetrieval=true").Build();

        private static async Task DrainAsync(MySqlQueryRunner runner, string script, CancellationToken ct, List<int>? finished = null)
        {
            await foreach (var item in runner.StreamQuery(script, 100, onNotice: _ => { }, ct: ct))
            {
                if (item is StatementFinished statement)
                {
                    finished?.Add(statement.StatementIndex);
                }
            }
        }

        // ---- The server's row limit ----

        private MySqlCopyServer Server => new(_fixture.Host, _fixture.Port, _fixture.IsMariaDb);

        // What a run sees stays the session's own, what the app reads has no limit. A run ends with a reset of the session, so twice.
        [Theory]
        [InlineData("sql_select_limit", "1")]
        [InlineData("init_connect", "SET sql_select_limit = 1")]
        public async Task A_run_keeps_the_servers_row_limit_and_the_app_reads_without_it(string variable, string value)
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            // Not an administrator, for whom init_connect doesn't run, and new, so that no pooled connection is older than the setting.
            var user = $"limit_{Guid.NewGuid():N}"[..16];
            await _fixture.RunScriptAsync($"CREATE USER '{user}'@'%' IDENTIFIED BY 'Limit-user-1'; GRANT SELECT ON {MySqlServerFixture.RunDatabase}.* TO '{user}'@'%';");
            try
            {
                await using var global = await Server.WithGlobalAsync(variable, value);
                // With the global one the client gets a used connection from the pool: the value read then is not the app's own
                // "no limit". (With init_connect the driver's reset of such a connection loses the value, so this one is new.)
                if (variable == "sql_select_limit")
                {
                    await (await ConnectAsync(user, "Limit-user-1")).DisposeAsync();
                }
                await using var client = await ConnectAsync(user, "Limit-user-1");
                for (var run = 0; run < 2; run++)
                {
                    Assert.Single(await RowsAsync(client.Queries, "select id from big"));
                    var tables = (await client.Schema.GetTables()).Select(table => table.Name).ToList();
                    Assert.Contains("big", tables);
                    Assert.Contains("written", tables);
                }
                // MySQL shows the limit as a step of the plan.
                if (!_fixture.IsMariaDb)
                {
                    var plan = new List<object?>();
                    await foreach (var item in client.Queries.StreamPlan("select id from big", analyze: false))
                    {
                        if (item is QueryBatch batch)
                        {
                            plan.Add(batch.Rows[0][0]);
                        }
                    }
                    Assert.Contains("Limit: 1 row", Assert.IsType<string>(Assert.Single(plan)));
                }
            }
            finally
            {
                await _fixture.RunScriptAsync($"DROP USER '{user}'@'%';");
            }
        }

        // What the app sends before a script must not show in the script's first statement. With its own LIMIT, the statement has
        // a row also under a limit of 0.
        [Theory]
        [InlineData(null)]
        [InlineData("5")]
        [InlineData("0")]
        public async Task A_runs_first_statement_sees_the_session_as_the_server_set_it(string? limit)
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await using var global = limit is null ? null : await Server.WithGlobalAsync("sql_select_limit", limit);
            await using var client = await ConnectAsync(MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword);

            var row = Assert.Single(await RowsAsync(client.Queries, "select row_count(), found_rows(), last_insert_id(), @@warning_count, @@sql_select_limit limit 1"));

            // MySQL warns of this very statement's FOUND_ROWS(), which is deprecated.
            Assert.Equal(["-1", "1", "0", _fixture.IsMariaDb ? "0" : "1", limit ?? "18446744073709551615"], row.Select(value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)));
            if (limit == "0")
            {
                Assert.Empty(await RowsAsync(client.Queries, "select id from big"));
                Assert.Contains("big", (await client.Schema.GetTables()).Select(table => table.Name));
            }
        }

        private async Task<IDatabaseClient> ConnectAsync(string user, string password, string database = MySqlServerFixture.RunDatabase)
        {
            var settings = new ConnectionSettings
            {
                ServerType = ServerType.MySQL,
                ServerName = _fixture.Host,
                Port = _fixture.Port,
                UserName = user,
                Password = password,
                DatabaseName = database
            };
            var addresses = await Dns.GetHostAddressesAsync(_fixture.Host);
            return await new MySqlProvider().ConnectAsync(
                settings, addresses.OrderBy(address => address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork).Take(1).ToList(), database);
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlRunnerTestsOnMySql : MySqlRunnerTests
    {
        public MySqlRunnerTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlRunnerTestsOnMariaDb : MySqlRunnerTests
    {
        public MySqlRunnerTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
