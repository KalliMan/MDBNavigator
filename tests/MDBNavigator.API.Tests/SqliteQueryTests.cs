using MDBNavigator.API.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Running scripts on a SQLite file through the API and the hub. What the runner does by itself is in the provider's unit tests
    // (SqliteQueryRunnerTests); here is what it does together with the queue, Stop and the run's limits.
    [Collection(SqliteCollection.Name)]
    public class SqliteQueryTests
    {
        private const string Endless = "with recursive r(x) as (select 1 union all select x + 1 from r) ";

        private readonly SqliteAppFixture _fixture;

        public SqliteQueryTests(SqliteAppFixture fixture) => _fixture = fixture;

        private Task<QueryRun> RunAsync(string sql, string database = SqliteAppFixture.Database) => SqliteAppFixture.RunAsync(_fixture.Factory, sql, database);

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();
        private static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        // An app of its own with other settings, on the fixture's folder.
        private async Task WithSettingsAsync(Dictionary<string, string> settings, Func<ApiFactory, Task> test)
        {
            settings["Sqlite:Folder"] = _fixture.Folder;
            var factory = new ApiFactory(settings);
            try
            {
                await test(factory);
            }
            finally
            {
                await factory.DisposeAsync();
                SqliteConnection.ClearAllPools();
                File.Delete(factory.AppDbPath);
            }
        }

        [Fact]
        public async Task A_script_streams_its_results_and_finishes()
        {
            var run = await RunAsync("select id, email, note, 9223372036854775807 as big, 1e999 as infinite, x'00ff' as raw from customer;\n"
                + "create temp table n(a);\ninsert into n values (1), (2);\nselect a from n");

            Assert.Equal("Completed", Status(run));
            Assert.Equal([1, 2, 3, 4], run.Statements.Select(statement => statement.GetProperty("line").GetInt32()));
            var first = run.Batches[0];
            Assert.Equal("[[1,\"a@example.test\",null,\"9223372036854775807\",\"Infinity\",\"0x00FF\"]]", first.GetProperty("rows").GetRawText());
            Assert.Equal(["INTEGER", "varchar(200)", "", "", "", ""],
                first.GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("dataTypeName").GetString()));
            Assert.Equal([-1, -1, 2, -1], run.StatementResults!.Select(result => result.GetProperty("recordsAffected").GetInt32()));
            Assert.Equal(3, run.Finished.GetProperty("rowCount").GetInt32());
        }

        [Theory]
        [InlineData("insert into other values (1)", "Error 8: attempt to write a readonly database\nHINT: The SQLite files on this server can only be read.")]
        [InlineData("select 1; attach 'shop.db' as shop; select 2", "not authorized")]
        [InlineData("vacuum into 'copy.db'", "authorization denied")]
        [InlineData("select 1; select nosuch from other", "no such column: nosuch")]
        public async Task A_statement_that_fails_ends_the_script_with_SQLites_message(string sql, string message)
        {
            var run = await RunAsync(sql, "second.sqlite");

            Assert.Equal("Failed", Status(run));
            Assert.Contains(message, Error(run));
            Assert.DoesNotContain(run.Statements, statement => statement.GetProperty("statementIndex").GetInt32() == 2);
            // The message can name what the user typed, so the log names only the kind.
            Assert.Contains("SqliteFileException", Assert.Single(_fixture.Factory.Log.With(run.ExecutionId)));
            // Without the hint, which the log would never hold.
            Assert.DoesNotContain(message.Split('\n')[0], _fixture.Factory.Log.With(run.ExecutionId)[0]);
        }

        // The extended number says which constraint it was; the primary one, 19, doesn't.
        [Fact]
        public async Task The_log_has_SQLites_extended_number()
        {
            var run = await RunAsync("create temp table n(a unique); insert into n values (1), (1)");

            Assert.EndsWith("SqliteFileException 2067", Assert.Single(_fixture.Factory.Log.With(run.ExecutionId)).TrimEnd());
        }

        [Fact]
        public async Task An_error_names_its_statement_and_is_marked_in_the_script()
        {
            const string script = "select 'é😀';\r\nselect *\r\n  frm other";
            var run = await RunAsync(script, "second.sqlite");

            Assert.Equal("Statement 2 of 2 (line 2): near \"frm\": syntax error", Error(run));
            Assert.Equal(script.IndexOf("frm", StringComparison.Ordinal), run.Finished.GetProperty("errorOffset").GetInt32());

            var refused = await RunAsync("insert into other values (1), (2)", "second.sqlite");
            Assert.Equal(JsonValueKind.Null, refused.Finished.GetProperty("errorOffset").ValueKind);
            Assert.Equal(-1, refused.Finished.GetProperty("recordsAffected").GetInt32());
            Assert.Empty(refused.StatementResults!);
        }

        // The message quotes the value: the user gets it, the log only the number.
        [Fact]
        public async Task A_rows_value_in_an_error_is_never_logged()
        {
            var value = $"secret-{Guid.NewGuid():N}";
            // In two parts, as the text of a query could be logged some day.
            var run = await RunAsync($"select json_extract('{{}}', '{value[..20]}' || '{value[20..]}')");

            Assert.Contains(value, Error(run));
            Assert.EndsWith("SqliteFileException 1", Assert.Single(_fixture.Factory.Log.With(run.ExecutionId)).TrimEnd());
            Assert.Empty(_fixture.Factory.Log.With(value));
        }

        [Fact]
        public async Task Stop_ends_an_endless_query_and_the_next_run_works()
        {
            using var client = await _fixture.NewUserAsync();
            var connectionId = await SqliteAppFixture.ConnectAsync(client);
            await using var hub = await SqliteAppFixture.ListenAsync(_fixture.Factory, client);

            var executionId = await SqliteAppFixture.StartAsync(client, connectionId, Endless + "select count(*) from r; select 'next'");
            await hub.WaitForStatementStartedAsync(executionId, TimeSpan.FromSeconds(10));
            await client.PostAsync($"/api/databaseCommand/cancel/{executionId}", null).ShouldBeAsync(HttpStatusCode.NoContent);
            var stopped = await SqliteAppFixture.FinishAsync(hub, executionId);

            // A run that doesn't stop within 10 seconds is Failed.
            Assert.Equal("Cancelled", Status(stopped));
            Assert.Empty(stopped.Batches);
            Assert.Equal("Completed", Status(await SqliteAppFixture.FinishAsync(hub, await SqliteAppFixture.StartAsync(client, connectionId, "select 1"))));
        }

        [Fact]
        public Task The_runs_time_limit_ends_a_query() => WithSettingsAsync(new()
        {
            ["QueryExecution:MaxRunSeconds"] = "2",
        }, async factory =>
        {
            var tooLong = await SqliteAppFixture.RunAsync(factory, Endless + "select count(*) from r");
            Assert.Equal(("Failed", "Stopped after 2 seconds, this server's time limit for one run."), (Status(tooLong), Error(tooLong)));
        });

        [Fact]
        public Task The_runs_row_limit_ends_a_script() => WithSettingsAsync(new()
        {
            ["QueryExecution:MaxRowsPerRun"] = "1500",
            ["QueryExecution:MaxRowsPerResultSet"] = "1000",
        }, async factory =>
        {
            // Each result ends at 1,000 rows, and the run at the second.
            var tooMuch = await SqliteAppFixture.RunAsync(factory, string.Concat(Enumerable.Repeat(Endless + "select x from r;", 4)));
            Assert.Equal("Failed", Status(tooMuch));
            Assert.Contains("this server's row limit for one run", Error(tooMuch));
            Assert.Equal(2, tooMuch.Batches.Max(batch => batch.GetProperty("resultSetIndex").GetInt32()) + 1);
            Assert.True(tooMuch.Batches.First(batch => batch.GetProperty("isLastBatch").GetBoolean()).GetProperty("truncated").GetBoolean());
        });

        [Fact]
        public Task A_run_without_a_free_place_says_so_and_runs_when_there_is_one() => WithSettingsAsync(new()
        {
            ["Sqlite:MaxConcurrentQueries"] = "1",
        }, async factory =>
        {
            using var client = await SqliteAppFixture.NewUserAsync(factory);
            var connectionId = await SqliteAppFixture.ConnectAsync(client);
            await using var hub = await SqliteAppFixture.ListenAsync(factory, client);
            var first = await SqliteAppFixture.StartAsync(client, connectionId, Endless + "select count(*) from r");
            await hub.WaitForStatementStartedAsync(first, TimeSpan.FromSeconds(10));

            var second = await SqliteAppFixture.StartAsync(client, connectionId, "select 1");
            for (var i = 0; i < 400 && hub.Notices(second).Count == 0; i++)
            {
                await Task.Delay(50);
            }
            Assert.Equal("Waiting for a free place: the limit of SQLite queries at once on this server is 1 (Sqlite:MaxConcurrentQueries).",
                Assert.Single(hub.Notices(second)).GetProperty("message").GetString());
            Assert.Empty(hub.Statements(second));

            // One runs and one waits: that is all.
            var third = await SqliteAppFixture.FinishAsync(hub, await SqliteAppFixture.StartAsync(client, connectionId, "select 1"));
            Assert.Equal(("Failed", "This server is busy with SQLite queries: 1 of them may run and 1 more may wait (Sqlite:MaxConcurrentQueries). Try again in a moment."),
                (Status(third), Error(third)));

            await client.PostAsync($"/api/databaseCommand/cancel/{first}", null).ShouldBeAsync(HttpStatusCode.NoContent);
            Assert.Equal("Completed", Status(await SqliteAppFixture.FinishAsync(hub, second)));
        });

        [Fact]
        public Task A_query_that_needs_too_much_memory_is_stopped() => WithSettingsAsync(new()
        {
            ["Sqlite:MaxMemoryBytes"] = "67108864",
        }, async factory =>
        {
            var run = await SqliteAppFixture.RunAsync(factory, Endless + "select x from r order by zeroblob(1000) || x");
            Assert.Equal("Failed", Status(run));
            Assert.Contains("(Sqlite:MaxMemoryBytes), so this one was stopped.", Error(run));
        });
    }
}
