using MDBNavigator.API.Tests.Infrastructure;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The warnings of MySQL and MariaDB as notices (plan 2.10c, decisions 4 to 8); mirrors SqlServerMessagesTests. Written once, run
    // against both servers. The facts run as root in the run database (CreateRunDatabaseAsync), whose table "big" has 1,000 rows.
    public abstract class MySqlMessagesTests
    {
        // The table of the facts that make a warning: a value that doesn't fit.
        private const string Temp = "create temporary table w (a tinyint);";

        private readonly MySqlServerFixture _fixture;

        protected MySqlMessagesTests(MySqlServerFixture fixture) => _fixture = fixture;

        private static string? Severity(JsonElement notice) => notice.GetProperty("severity").GetString();

        private static string? Message(JsonElement notice) => notice.GetProperty("message").GetString();

        private static int StatementIndex(JsonElement notice) => notice.GetProperty("statementIndex").GetInt32();

        private static long Number(JsonElement value) => value.ValueKind == JsonValueKind.String ? long.Parse(value.GetString()!) : value.GetInt64();

        private static List<JsonElement[]> Rows(QueryRun run) => run.Batches
            .SelectMany(batch => batch.GetProperty("rows").EnumerateArray())
            .Select(row => row.EnumerateArray().ToArray())
            .ToList();

        private async Task<QueryRun> RunAsync(string sql)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(
                MySqlServerFixture.RootUser, MySqlServerFixture.RootPassword, MySqlServerFixture.RunDatabase));
            await using var hub = await session.ListenAsync();
            return await MySqlServerFixture.RunAsync(session, connectionId, sql, hub, MySqlServerFixture.RunDatabase);
        }

        [Fact]
        public async Task A_warning_of_a_statement_without_rows_arrives_with_the_servers_level_and_number()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync($"{Temp} insert ignore into w values (999)");

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var notice = Assert.Single(run.Notices!);
            Assert.Equal("Warning", Severity(notice));
            Assert.Equal("1264: Out of range value for column 'a' at row 1", Message(notice));
            Assert.Equal(1, StatementIndex(notice));
            Assert.Equal(JsonValueKind.Null, notice.GetProperty("detail").ValueKind);
            Assert.Equal(JsonValueKind.Null, notice.GetProperty("hint").ValueKind);
        }

        [Fact]
        public async Task A_warning_of_a_statement_with_rows_arrives_too()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("select 1/0");

            var notice = Assert.Single(run.Notices!);
            Assert.Equal("Warning", Severity(notice));
            Assert.Equal("1365: Division by 0", Message(notice));
            Assert.Single(Rows(run));
        }

        [Fact]
        public async Task A_note_comes_as_a_note_and_a_statement_that_warns_of_nothing_adds_none()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("drop table if exists nope; select 1; do 1; select 2");

            var notice = Assert.Single(run.Notices!);
            Assert.Equal(0, StatementIndex(notice));
            Assert.Equal("Note", Severity(notice));
            Assert.Equal("1051: Unknown table 'run_tests.nope'", Message(notice));
        }

        // Asking for the warnings sets ROW_COUNT() to -1, so the app doesn't ask when the next statement may read it (decision 5).
        [Fact]
        public async Task The_warnings_are_not_asked_for_before_a_statement_that_reads_the_row_count()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync($"{Temp} insert ignore into w values (999), (1000); select row_count()");

            Assert.Empty(run.Notices!);
            Assert.Equal(2, Number(Assert.Single(Rows(run))[0]));
        }

        [Fact]
        public async Task The_warnings_are_not_asked_for_before_a_stored_function_that_may_read_the_row_count()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            await _fixture.RunScriptAsync("create function run_tests.rc() returns int not deterministic no sql return row_count();");

            var inserted = await RunAsync($"{Temp} insert ignore into w values (999), (1000); insert into written (id) values (run_tests.rc()); select id from written");
            Assert.Empty(inserted.Notices!);
            Assert.Equal(2, Number(Assert.Single(Rows(inserted))[0]));

            var updated = await RunAsync(
                $"insert into written values (0); {Temp} insert ignore into w values (999), (1000); update written set id = run_tests.rc(); select id from written");
            Assert.Empty(updated.Notices!);
            Assert.Equal([2, 2], Rows(updated).Select(row => Number(row[0])));
        }

        // The script's own SHOW WARNINGS still lists them, and a new warning after it is not lost.
        [Fact]
        public async Task The_scripts_own_show_warnings_is_not_asked_again()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync($"{Temp} insert ignore into w values (999); show warnings; select 1/0");

            Assert.Equal([1, 3], run.Notices!.Select(StatementIndex));
            Assert.Equal(["1264: Out of range value for column 'a' at row 1", "1365: Division by 0"], run.Notices!.Select(Message));
            Assert.Equal(1, run.StatementResults![2].GetProperty("rowCount").GetInt64());
        }

        // One text under DELIMITER with two statements: the driver reports only the last one's count, so the app asks the server.
        // MariaDB keeps the list through the SET, so the warning is the first statement's, once; MySQL clears it at the SET.
        [Fact]
        public async Task A_text_with_several_statements_gets_its_warning_at_its_own_statement_once()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync($"{Temp}\nDELIMITER $$\ninsert ignore into w values (999); set @a = 1 $$\nselect 1 $$");

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            if (_fixture.IsMariaDb)
            {
                var notice = Assert.Single(run.Notices!);
                Assert.Equal(1, StatementIndex(notice));
                Assert.Equal("1264: Out of range value for column 'a' at row 1", Message(notice));
            }
            else
            {
                Assert.Empty(run.Notices!);
            }
        }

        [Fact]
        public async Task The_warnings_of_the_last_statement_of_a_procedure_arrive_for_its_call()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            // In two runs: on MariaDB the warnings of a CALL that follows another statement in the same script are left out, because
            // the statement before wasn't asked (it may have set ROW_COUNT() for the CALL) and MariaDB keeps old warnings through a CALL.
            var made = await RunAsync(
                "create table warned (a tinyint);\nDELIMITER $$\ncreate procedure warns() begin select 1 as a; insert ignore into warned values (999); end$$\nDELIMITER ;");
            Assert.Equal("Completed", made.Finished.GetProperty("status").GetString());

            var run = await RunAsync("call warns()");

            Assert.Equal("Completed", run.Finished.GetProperty("status").GetString());
            var notice = Assert.Single(run.Notices!);
            Assert.Equal(0, StatementIndex(notice));
            Assert.StartsWith("1264: ", Message(notice));
        }

        [Fact]
        public async Task More_warnings_than_the_server_keeps_are_counted_in_one_note()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync($"{Temp} set max_error_count = 64; insert ignore into w select 999 from big");

            var notices = run.Notices!;
            Assert.Equal(65, notices.Count);
            Assert.All(notices, notice => Assert.Equal(2, StatementIndex(notice)));
            // First: the run keeps only its first 1,000 notices, so a note behind the warnings could be cut off.
            Assert.Equal("Note", Severity(notices[0]));
            Assert.Equal("The server counted 1,000 warnings and kept the first 64 (max_error_count).", Message(notices[0]));
        }

        // The server's own limit: 1,024 on MySQL, 64 on MariaDB. On MySQL that is more than the 1,000 notices a run keeps, so the
        // note about the count must come before the warnings to reach the user at all.
        [Fact]
        public async Task The_note_about_the_count_reaches_the_user_with_the_servers_own_limit()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();
            var kept = _fixture.IsMariaDb ? 64 : 1024;

            var run = await RunAsync($"{Temp} insert ignore into w select 999 from big a, big b limit 1500");

            var notices = run.Notices!;
            Assert.Equal("Note", Severity(notices[0]));
            Assert.Equal($"The server counted 1,500 warnings and kept the first {kept:N0} (max_error_count).", Message(notices[0]));
            if (_fixture.IsMariaDb)
            {
                Assert.Equal(kept + 1, notices.Count);
            }
            else
            {
                // The note and 1,024 warnings are 1,025 notices; the run sends 1,000 and says how many more.
                Assert.Equal(1001, notices.Count);
                Assert.Equal("25 more notices were not shown.", Message(notices[^1]));
            }
        }

        [Fact]
        public async Task A_statement_that_fails_in_a_procedure_still_reports_what_else_the_server_says()
        {
            await using var database = await _fixture.CreateRunDatabaseAsync();

            var run = await RunAsync("DELIMITER $$\ncreate procedure bad() begin select * from nosuch; end$$\nDELIMITER ;\ncall bad()");

            Assert.Equal("Failed", run.Finished.GetProperty("status").GetString());
            Assert.Contains("Error 1146 (42S02): ", run.Finished.GetProperty("error").GetString());
            // MariaDB adds where in the procedure it happened; MySQL adds nothing, and the error itself isn't repeated.
            if (_fixture.IsMariaDb)
            {
                var notice = Assert.Single(run.Notices!);
                Assert.Equal("Note", Severity(notice));
                Assert.StartsWith("4094: At line", Message(notice));
            }
            else
            {
                Assert.Empty(run.Notices!);
            }
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlMessagesTestsOnMySql : MySqlMessagesTests
    {
        public MySqlMessagesTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlMessagesTestsOnMariaDb : MySqlMessagesTests
    {
        public MySqlMessagesTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
