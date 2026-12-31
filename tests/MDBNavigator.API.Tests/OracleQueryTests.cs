using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Oracle;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Running scripts on Oracle through the app; mirrors MySqlQueryTests. Written once, run against Oracle Free and XE. Each fact signs
    // in a fresh user, connects as the run user (OracleServerFixture.RunnerUser) and listens on the hub before it starts a run.
    public abstract class OracleQueryTests
    {
        private readonly OracleServerFixture _fixture;

        protected OracleQueryTests(OracleServerFixture fixture) => _fixture = fixture;

        // One signed-in tab with its connection and hub.
        private sealed class Tab : IAsyncDisposable
        {
            private readonly ApiSession _session;
            private readonly HubListener _hub;
            private readonly string _connectionId;

            private Tab(ApiSession session, HubListener hub, string connectionId)
            {
                _session = session;
                _hub = hub;
                _connectionId = connectionId;
            }

            public static async Task<Tab> OpenAsync(OracleServerFixture fixture)
            {
                var (session, _, _) = await fixture.App.NewUserAsync();
                var connectionId = await fixture.ConnectAsync(session, fixture.ConnectBody(OracleServerFixture.RunnerUser, OracleServerFixture.UserPassword));
                return new Tab(session, await session.ListenAsync(), connectionId);
            }

            public Task<QueryRun> RunAsync(string sql) => OracleServerFixture.RunAsync(_session, _connectionId, sql, _hub);

            public async ValueTask DisposeAsync()
            {
                await _hub.DisposeAsync();
                _session.Dispose();
            }
        }

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        private static List<JsonElement[]> Rows(QueryRun run) => run.Batches
            .SelectMany(batch => batch.GetProperty("rows").EnumerateArray())
            .Select(row => row.EnumerateArray().ToArray())
            .ToList();

        private static (string? Severity, string? Message)[] Notices(QueryRun run)
            => run.Notices!.Select(notice => (notice.GetProperty("severity").GetString(), notice.GetProperty("message").GetString())).ToArray();

        private static int[] Affected(QueryRun run) => run.StatementResults!.Select(result => result.GetProperty("recordsAffected").GetInt32()).ToArray();

        private Task<long> SavedAsync(params int[] ids)
            => _fixture.ScalarAsync($"select count(*) from schema_runner.run_rows where id in ({string.Join(',', ids)})");

        private static string Insert(int id) => $"insert into run_rows values ({id}, 'x')";

        [Fact]
        public async Task A_query_an_insert_and_a_block_each_finish_and_the_insert_is_saved()
        {
            await using var tab = await Tab.OpenAsync(_fixture);
            var id = _fixture.NextId();

            var run = await tab.RunAsync($"select 1 from dual;\n{Insert(id)};\nbegin null; end;\n/");

            Assert.Equal("Completed", Status(run));
            Assert.Equal(3, run.StatementResults!.Count);
            Assert.Equal(1, Affected(run)[1]);
            Assert.Equal(1, await SavedAsync(id));
        }

        [Fact]
        public async Task What_a_script_with_its_own_transaction_did_not_commit_is_rolled_back_and_said()
        {
            await using var tab = await Tab.OpenAsync(_fixture);
            var (a, b) = (_fixture.NextId(), _fixture.NextId());

            var run = await tab.RunAsync($"{Insert(a)};\ncommit;\n{Insert(b)}");

            Assert.Equal("Completed", Status(run));
            Assert.Equal([("WARNING", OracleQueryRunner.RolledBack)], Notices(run));
            Assert.Equal(1, await SavedAsync(a));
            Assert.Equal(0, await SavedAsync(b));
        }

        [Fact]
        public async Task A_typed_savepoint_and_rollback_work_as_written()
        {
            await using var tab = await Tab.OpenAsync(_fixture);
            var (a, b) = (_fixture.NextId(), _fixture.NextId());

            var run = await tab.RunAsync($"{Insert(a)};\nsavepoint a;\n{Insert(b)};\nrollback to a;\ncommit");

            Assert.Equal("Completed", Status(run));
            Assert.Empty(run.Notices!);
            Assert.Equal(1, await SavedAsync(a));
            Assert.Equal(0, await SavedAsync(b));
        }

        [Fact]
        public async Task A_failed_statement_of_an_own_transaction_saves_nothing()
        {
            await using var tab = await Tab.OpenAsync(_fixture);
            var id = _fixture.NextId();

            var run = await tab.RunAsync($"savepoint a;\n{Insert(id)};\nselect nosuch from dual");

            Assert.Equal("Failed", Status(run));
            Assert.Equal([("WARNING", OracleQueryRunner.RolledBack)], Notices(run));
            Assert.Equal(0, await SavedAsync(id));
        }

        [Fact]
        public async Task A_read_only_transaction_with_queries_has_nothing_to_say()
        {
            await using var tab = await Tab.OpenAsync(_fixture);

            var run = await tab.RunAsync("set transaction read only;\nselect 1 from dual");

            Assert.Equal("Completed", Status(run));
            Assert.Empty(run.Notices!);
        }

        [Fact]
        public async Task A_failed_statement_ends_the_run_and_what_came_before_it_stays_saved()
        {
            await using var tab = await Tab.OpenAsync(_fixture);
            var (a, b) = (_fixture.NextId(), _fixture.NextId());

            var run = await tab.RunAsync($"{Insert(a)};\nselect nosuch from dual;\n{Insert(b)}");

            Assert.Equal("Failed", Status(run));
            Assert.Contains("ORA-00904", Error(run));
            Assert.Equal(1, await SavedAsync(a));
            Assert.Equal(0, await SavedAsync(b));
        }

        // The constraint is checked at the commit, which fails, and the row is gone.
        [Fact]
        public async Task A_commit_that_fails_counts_no_rows()
        {
            await using var tab = await Tab.OpenAsync(_fixture);

            var run = await tab.RunAsync("insert into run_late values (-1)");

            Assert.Equal("Failed", Status(run));
            Assert.Contains("ORA-02091", Error(run));
            Assert.Equal(-1, run.Finished.GetProperty("recordsAffected").GetInt32());
        }

        [Fact]
        public async Task A_trigger_may_use_new()
        {
            await using var tab = await Tab.OpenAsync(_fixture);
            try
            {
                var run = await tab.RunAsync("""
                    create table run_trg (id number, v varchar2(10));
                    create or replace trigger run_trg_bi before insert on run_trg for each row begin :new.v := 'x' || :new.id; end;
                    /
                    insert into run_trg (id) values (1);
                    select v from run_trg
                    """);

                Assert.Equal("Completed", Status(run));
                Assert.Equal("x1", Assert.Single(Rows(run))[0].GetString());
            }
            finally
            {
                await tab.RunAsync("drop table run_trg purge");
            }
        }

        [Fact]
        public async Task A_placeholder_is_explained()
        {
            await using var tab = await Tab.OpenAsync(_fixture);

            var run = await tab.RunAsync("select :id from dual");

            Assert.Equal("Failed", Status(run));
            Assert.Contains("ORA-01008", Error(run));
            Assert.Contains("A name after a colon, such as :id, stands for a value, and this app doesn't ask for one. Write the value itself.", Error(run));
        }

        [Fact]
        public async Task A_procedure_with_mistakes_is_made_with_a_warning()
        {
            await using var tab = await Tab.OpenAsync(_fixture);
            try
            {
                var run = await tab.RunAsync("create or replace procedure run_bad is begin nosuch(); end;\n/\nselect 1 from dual");

                Assert.Equal("Completed", Status(run));
                var notice = Assert.Single(Notices(run));
                Assert.Equal("WARNING", notice.Severity);
                Assert.Contains("ORA-24344", notice.Message);
            }
            finally
            {
                await tab.RunAsync("drop procedure run_bad");
            }
        }

        [Fact]
        public async Task The_cursors_that_a_block_returns_are_result_sets()
        {
            await using var tab = await Tab.OpenAsync(_fixture);

            var run = await tab.RunAsync("""
                declare
                  c1 sys_refcursor; c2 sys_refcursor;
                begin
                  open c1 for select 1 a from dual; dbms_sql.return_result(c1);
                  open c2 for select 2 b from dual; dbms_sql.return_result(c2);
                end;
                /
                """);

            Assert.Equal("Completed", Status(run));
            Assert.Equal([0, 1], run.Batches.Select(batch => batch.GetProperty("resultSetIndex").GetInt32()));
            // A number from an expression is a string: the server says nothing about its size.
            Assert.Equal(["1", "2"], Rows(run).Select(row => row[0].GetString()));
        }

        // Each cursor is open in the server until it is closed, and it allows a session some hundred.
        [Fact]
        public async Task A_cursor_as_a_column_is_shown_as_such_over_many_rows()
        {
            await using var tab = await Tab.OpenAsync(_fixture);

            var run = await tab.RunAsync("select cursor(select 1 from dual) c from run_big where rownum <= 2000");

            Assert.Equal("Completed", Status(run));
            var rows = Rows(run);
            Assert.Equal(2000, rows.Count);
            Assert.All(rows, row => Assert.Equal("[cursor]", row[0].GetString()));
        }

        [Fact]
        public async Task The_lines_of_sql_plus_are_said_or_run()
        {
            await using var tab = await Tab.OpenAsync(_fixture);

            var run = await tab.RunAsync("set define off\nprompt Hello\nselect 1 from dual;\n/\nexec dbms_output.put_line('x')\nshow errors");

            Assert.Equal("Completed", Status(run));
            Assert.Equal(2, run.StatementResults!.Count);
            Assert.Equal(
            [
                ("NOTE", "Skipped lines 1 and 6: SET and SHOW ERRORS are commands of SQL*Plus and mean nothing here."),
                ("NOTE", "The / in line 4 did nothing: the statement before it had already ended at its semicolon. SQL*Plus would run that statement a second time."),
                ("PROMPT", "Hello")
            ], Notices(run));
        }

        [Fact]
        public async Task A_command_that_the_app_does_not_have_runs_nothing()
        {
            await using var tab = await Tab.OpenAsync(_fixture);
            var id = _fixture.NextId();

            var run = await tab.RunAsync($"{Insert(id)};\nspool x");

            Assert.Equal("Failed", Status(run));
            Assert.Equal("Line 2: SPOOL is a command of SQL*Plus, not of the server, and this app doesn't have it. Nothing was run.", Error(run));
            Assert.Empty(run.Statements);
            Assert.Equal(0, await SavedAsync(id));
        }

        [Fact]
        public async Task A_change_to_the_session_does_not_reach_the_next_run()
        {
            await using var tab = await Tab.OpenAsync(_fixture);
            const string query = "select to_char(date '2026-01-22') d, sys_context('USERENV', 'SESSIONID') s from dual";

            var changed = await tab.RunAsync($"alter session set nls_date_format = 'YYYY';\n{query}");
            var next = await tab.RunAsync(query);

            Assert.Equal("2026", Assert.Single(Rows(changed))[0].GetString());
            Assert.Equal("2026-01-22 00:00:00", Assert.Single(Rows(next))[0].GetString());
            // Also what the app doesn't set when a session starts must be gone: the connection is not used again.
            Assert.NotEqual(Rows(changed)[0][1].GetString(), Rows(next)[0][1].GetString());
        }

        private async Task AssertValuesAsync(string query, string expectedRow, string[] types, string[] categories)
        {
            await using var tab = await Tab.OpenAsync(_fixture);

            var run = await tab.RunAsync(query);

            Assert.True(Status(run) == "Completed", Error(run));
            var fields = run.Batches[0].GetProperty("fields").EnumerateArray().ToArray();
            Assert.Equal(types, fields.Select(field => field.GetProperty("dataTypeName").GetString()));
            Assert.Equal(categories, fields.Select(field => field.GetProperty("category").GetString()));
            var row = Assert.Single(Rows(run));
            var expected = JsonDocument.Parse(expectedRow).RootElement.EnumerateArray().ToArray();
            Assert.Equal(expected.Length, row.Length);
            for (var i = 0; i < row.Length; i++)
            {
                Assert.True(JsonElement.DeepEquals(expected[i], row[i]), $"Column {i + 1}: expected {expected[i].GetRawText()}, got {row[i].GetRawText()}.");
            }
        }

        [Fact]
        public Task Numbers_dates_and_special_floats_keep_all_their_digits() => AssertValuesAsync(
            "select cast(1 as number(9)) a, cast(1 as number(10)) b, cast(-12.50 as number(10,2)) c, 1/3 d, cast(700 as number(5,-2)) f, "
            + "cast(0.1 as binary_float) g, binary_double_nan h, -binary_float_infinity i, date '2026-01-22' j, timestamp '-0044-03-15 01:02:03' k from dual",
            """[1, "1", "-12.5", "0.3333333333333333333333333333333333333333", 700, 0.1, "NaN", "-Infinity", "2026-01-22 00:00:00", "-0044-03-15 01:02:03.000000000"]""",
            ["NUMBER(9)", "NUMBER(10)", "NUMBER(10,2)", "NUMBER", "NUMBER(5,-2)", "BINARY_FLOAT", "BINARY_DOUBLE", "BINARY_FLOAT", "DATE", "TIMESTAMP(9)"],
            ["Number", "Number", "Number", "Number", "Number", "Number", "Number", "Number", "DateTime", "DateTime"]);

        [Fact]
        public Task Times_with_zones_and_intervals_are_written_as_oracle_writes_them() => AssertValuesAsync(
            "select cast(timestamp '2026-01-22 15:19:01.1234' as timestamp(4)) a, timestamp '2026-07-22 15:19:01.5 Europe/Berlin' b, "
            + "timestamp '2026-01-22 15:19:01.5 -03:30' c, cast(timestamp '2026-07-22 15:19:01.5 Europe/Berlin' as timestamp with local time zone) d, "
            + "interval '5 04:03:02.123456789' day(3) to second(9) e, interval '-3-2' year(4) to month f from dual",
            """["2026-01-22 15:19:01.1234", "2026-07-22 15:19:01.500000000 Europe/Berlin", "2026-01-22 15:19:01.500000000 -03:30", "2026-07-22 13:19:01.500000", "+005 04:03:02.123456789", "-0003-02"]""",
            ["TIMESTAMP(4)", "TIMESTAMP(9) WITH TIME ZONE", "TIMESTAMP(9) WITH TIME ZONE", "TIMESTAMP(6) WITH LOCAL TIME ZONE", "INTERVAL DAY(3) TO SECOND(9)",
                "INTERVAL YEAR(4) TO MONTH"],
            ["DateTime", "DateTime", "DateTime", "DateTime", "Other", "Other"]);

        [Fact]
        public Task Text_binary_and_what_cannot_be_read_are_shown() => AssertValuesAsync(
            "select cast('ab' as char(5)) a, n'ö' b, to_clob('cl') c, to_nclob('nö') d, hextoraw('00ff') e, to_blob(hextoraw('00ff')) f, empty_clob() g, "
            + "empty_blob() h, xmltype('<a>1</a>') i, bfilename('D', 'f.txt') j, '' k, sys.anydata.convertnumber(1) m, sys.odcinumberlist(1,2) n from dual",
            """["ab   ", "ö", "cl", "nö", "00FF", "00FF", "", "", "<a>1</a>", "[BFILE]", null, "[SYS.ANYDATA]", "[SYS.ODCINUMBERLIST]"]""",
            ["CHAR", "NCHAR", "CLOB", "NCLOB", "RAW", "BLOB", "CLOB", "BLOB", "XMLTYPE", "BFILE", "CHAR", "SYS.ANYDATA", "SYS.ODCINUMBERLIST"],
            ["Text", "Text", "Text", "Text", "Binary", "Binary", "Text", "Binary", "Text", "Other", "Text", "Other", "Other"]);

        // The types that came after 19c, on the server that has them.
        [Fact]
        public Task The_newer_types_are_shown() => _fixture.Service == "FREEPDB1"
            ? AssertValuesAsync(
                """select true a, json('{"a":1}') b, to_vector('[1.5,2]') c from dual""",
                """[true, "{\"a\":1}", "[1.5,2]"]""",
                ["BOOLEAN", "JSON", "VECTOR(*, *)"],
                ["Boolean", "Json", "Other"])
            : AssertValuesAsync(
                """select json('{"a":1}') b from dual""",
                """["{\"a\":1}"]""",
                ["JSON"],
                ["Json"]);
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleQueryTestsOnFree : OracleQueryTests
    {
        public OracleQueryTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleQueryTestsOnXe : OracleQueryTests
    {
        public OracleQueryTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
