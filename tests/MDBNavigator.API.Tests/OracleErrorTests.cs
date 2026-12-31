using MDBNavigator.API.Tests.Infrastructure;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Oracle's errors with their place in the script, the mistakes of what a script creates, and what it prints (plan 2.21c). Mirrors
    // MySqlErrorTests and MySqlMessagesTests. Written once, run against Oracle Free and XE.
    public abstract class OracleErrorTests
    {
        private const string SlashHint = "PL/SQL ends only at a line with nothing but a slash. If this statement isn't meant to be part of the block, put a line with / before it.";
        private const string CutNote = "Only the beginning of what this run printed is shown: at most 10,000 lines and 500,000 characters.";

        private readonly OracleServerFixture _fixture;

        protected OracleErrorTests(OracleServerFixture fixture) => _fixture = fixture;

        private async Task<QueryRun> RunAsync(string sql)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using (session)
            {
                var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(OracleServerFixture.RunnerUser, OracleServerFixture.UserPassword));
                await using var hub = await session.ListenAsync();
                return await OracleServerFixture.RunAsync(session, connectionId, sql, hub);
            }
        }

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private static string Error(QueryRun run) => run.Finished.GetProperty("error").GetString() ?? "";

        private static int? ErrorOffset(QueryRun run)
            => run.Finished.GetProperty("errorOffset") is { ValueKind: JsonValueKind.Number } offset ? offset.GetInt32() : null;

        private static (int Statement, string? Severity, string? Message)[] Notices(QueryRun run) => run.Notices!
            .Select(notice => (notice.GetProperty("statementIndex").GetInt32(), notice.GetProperty("severity").GetString(), notice.GetProperty("message").GetString())).ToArray();

        // ¦ is the place that must be marked, and isn't sent.
        [Theory]
        [InlineData("select 1 from dual;\nselect 'ä€😀', ¦nosuch from dual", "ORA-00904")]
        [InlineData("select * from ¦nosuch", "ORA-00942")]
        [InlineData("¦frm x", "ORA-00900")]
        [InlineData("/* c */ select 1 +¦", "ORA-00936")]
        [InlineData("declare x number;\r\nbegin\r\n  x := ¦nosuch;\r\nend;", "PLS-00201")]
        [InlineData("-- first\r\nbegin\r\n  null;\r\n  -- ä\r\n  ¦raise no_data_found;\r\nend;\r\n/", "ORA-01403")]
        [InlineData("select 1 from dual;\nexec dbms_output.put_line('ä' || ¦nosuch)", "PLS-00201")]
        [InlineData("exec   ¦raise_application_error(-20001, 'x')", "ORA-20001: x")]
        public async Task An_error_is_marked_where_it_is(string marked, string text)
        {
            var script = marked.Replace("¦", "", StringComparison.Ordinal);

            var run = await RunAsync(script);

            Assert.Equal("Failed", Status(run));
            Assert.Contains(text, Error(run));
            Assert.DoesNotContain("https://", Error(run));
            Assert.Equal(marked.IndexOf('¦', StringComparison.Ordinal), ErrorOffset(run));
        }

        [Fact]
        public async Task An_error_without_a_place_has_none()
        {
            var id = _fixture.NextId();

            var run = await RunAsync($"insert into run_rows values ({id}, 'x');\ninsert into run_rows values ({id}, 'x')");

            Assert.Equal("Failed", Status(run));
            Assert.StartsWith("Statement 2 of 2 (line 2): ORA-00001: ", Error(run));
            Assert.Null(ErrorOffset(run));
        }

        // The block is over when its cursor is read: the frame without a name is the one inside the function.
        [Fact]
        public async Task An_error_in_a_returned_cursor_marks_no_line_of_the_block()
        {
            try
            {
                var run = await RunAsync("""
                    create or replace function err_cursor return number is begin execute immediate 'begin raise value_error; end;'; return 1; end;
                    /
                    declare c sys_refcursor;
                    begin open c for select err_cursor() x from dual; dbms_sql.return_result(c); end;
                    """.ReplaceLineEndings("\n"));

                Assert.Equal("Failed", Status(run));
                Assert.Contains("ORA-06512: at line 1", Error(run));
                Assert.Null(ErrorOffset(run));
            }
            finally
            {
                await RunAsync("drop function err_cursor");
            }
        }

        // The frame without a name is the function's of the cursor's query; the block that returned it is over.
        [Fact]
        public async Task An_error_in_the_function_of_a_returned_cursor_marks_no_line_of_the_block()
        {
            var run = await RunAsync("""
                declare c sys_refcursor;
                begin null; open c for 'with function g return number is begin raise value_error; end; select g from dual';
                dbms_sql.return_result(c); end;
                """.ReplaceLineEndings("\n"));

            Assert.Equal("Failed", Status(run));
            Assert.Contains("ORA-06502", Error(run));
            Assert.Null(ErrorOffset(run));
        }

        [Theory]
        [InlineData("select * from run_rows where id = :id")]
        [InlineData("select rpad('x', 4000, 'x') || rpad('x', 4000, 'x') from dual")]
        [InlineData("select level from dual connect by prior dummy = dummy")]
        [InlineData("with function g return number is begin raise value_error; end; select 1, g from dual\n/")]
        public async Task An_error_that_the_server_places_on_something_else_has_no_place(string script)
        {
            var run = await RunAsync(script);

            Assert.Equal("Failed", Status(run));
            Assert.Null(ErrorOffset(run));
        }

        [Fact]
        public async Task A_missing_slash_is_explained()
        {
            const string script = "begin null; end;\nselect 1 from dual;";

            var run = await RunAsync(script);

            Assert.Equal("Failed", Status(run));
            Assert.EndsWith($"\nHINT: {SlashHint}", Error(run));
            Assert.Equal(script.IndexOf("select", StringComparison.Ordinal), ErrorOffset(run));
        }

        [Fact]
        public async Task The_mistakes_of_what_was_created_are_listed_and_the_run_goes_on()
        {
            // A table of its own: nobody can insert into one with a broken trigger.
            var run = await RunAsync("""
                create table err_rows (id number);
                create or replace
                  procedure err_proc is
                begin
                  dbms_output.put_line('ä€😀'); nosuch();
                  nosuch2();
                end;
                /
                create or replace trigger "err Trg" before insert on err_rows
                for each row when (new.id < 0)
                begin
                  nosuch();
                end;
                /
                create or replace force view err_view as select nosuch from err_rows;
                alter procedure err_proc compile;
                drop table err_rows purge;
                drop view err_view;
                drop procedure err_proc
                """.ReplaceLineEndings("\n"));

            Assert.True(Status(run) == "Completed", Error(run));
            Assert.Equal(
            [
                (1, "WARNING", "The procedure ERR_PROC was created with 2 errors."),
                (1, "ERROR", "Line 5, column 33: PLS-00201: identifier 'NOSUCH' must be declared"),
                (1, "ERROR", "Line 6, column 3: PLS-00201: identifier 'NOSUCH2' must be declared"),
                (2, "WARNING", "The trigger err Trg was created with 1 error."),
                (2, "ERROR", "Line 12, column 3: PLS-00201: identifier 'NOSUCH' must be declared"),
                (3, "WARNING", "The view ERR_VIEW was created with 1 error."),
                (3, "ERROR", "ORA-00904: \"NOSUCH\": invalid identifier"),
                (4, "WARNING", "The procedure ERR_PROC was compiled with 2 errors."),
                (4, "ERROR", "Line 3 of its text: PLS-00201: identifier 'NOSUCH' must be declared"),
                (4, "ERROR", "Line 4 of its text: PLS-00201: identifier 'NOSUCH2' must be declared")
            ], Notices(run));
        }

        [Fact]
        public async Task A_mistake_that_is_a_missing_slash_is_explained()
        {
            try
            {
                var run = await RunAsync("create or replace function err_slash return number is begin return 1; end;\nselect 1 from dual;");

                Assert.Equal("Completed", Status(run));
                Assert.Equal(SlashHint, run.Notices![1].GetProperty("hint").GetString());
            }
            finally
            {
                await RunAsync("drop function err_slash");
            }
        }

        [Fact]
        public async Task What_each_statement_prints_comes_with_it()
        {
            var run = await RunAsync("""
                begin dbms_output.put_line('a ä€😀'); dbms_output.put_line(''); dbms_output.put_line('b '); end;
                /
                select 1 from dual;
                exec dbms_output.put_line('c')
                exec dbms_output.put_line('')
                """.ReplaceLineEndings("\n"));

            Assert.True(Status(run) == "Completed", Error(run));
            Assert.Equal([(0, "DBMS_OUTPUT", "a ä€😀\n\nb "), (2, "DBMS_OUTPUT", "c"), (3, "DBMS_OUTPUT", "")], Notices(run));
        }

        // Read before the rollback, so the lines come before the word about it.
        [Fact]
        public async Task What_a_block_printed_before_it_failed_is_shown()
        {
            var run = await RunAsync($"savepoint a;\ninsert into run_rows values ({_fixture.NextId()}, 'x');\nbegin dbms_output.put_line('before'); raise no_data_found; end;");

            Assert.Equal("Failed", Status(run));
            Assert.Equal([(2, "DBMS_OUTPUT", "before"), (2, "WARNING", "What the script had not committed was rolled back.")], Notices(run));
        }

        [Fact]
        public async Task Only_the_first_10000_lines_of_a_run_are_shown()
        {
            var run = await RunAsync("""
                begin for i in 1..10000 loop dbms_output.put_line('l' || i); end loop; end;
                /
                exec dbms_output.put_line('one more')
                exec dbms_output.put_line('never')
                """.ReplaceLineEndings("\n"));

            Assert.True(Status(run) == "Completed", Error(run));
            var notices = Notices(run);
            Assert.Equal(2, notices.Length);
            Assert.EndsWith("\nl10000", notices[0].Message);
            Assert.Equal(10_000, notices[0].Message!.Split('\n').Length);
            Assert.Equal((1, "NOTE", CutNote), notices[1]);
        }

        [Fact]
        public async Task Only_the_first_500000_characters_of_a_run_are_shown()
        {
            var run = await RunAsync("begin for i in 1..200 loop dbms_output.put_line(rpad('ü', 10000, 'ü')); end loop; end;");

            Assert.True(Status(run) == "Completed", Error(run));
            Assert.Equal([500_000, CutNote.Length], Notices(run).Select(notice => notice.Message!.Length));
        }

        // 50 lines of 9,999 characters and 49 line breaks between them make 499,999; with one more line of nothing, 500,000.
        [Fact]
        public async Task A_run_that_prints_just_500000_characters_gets_no_note()
        {
            var run = await RunAsync("begin for i in 1..50 loop dbms_output.put_line(rpad('x', 9999, 'x')); end loop; dbms_output.put_line(''); end;");

            Assert.True(Status(run) == "Completed", Error(run));
            Assert.Equal([500_000], Notices(run).Select(notice => notice.Message!.Length));
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleErrorTestsOnFree : OracleErrorTests
    {
        public OracleErrorTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleErrorTestsOnXe : OracleErrorTests
    {
        public OracleErrorTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
