namespace MDBNavigator.Providers.SqlServer.Tests
{
    // Where a batch's error is: SQL Server's line turned into an offset, and the module a batch creates, whose errors are
    // in the batch's own text. Lines are counted as SQL Server counts them (checked on SQL Server 2022): '\n' ends a line,
    // '\r\n' counts once, a lone '\r' doesn't.
    public class SqlServerErrorPlaceTests
    {
        private static SqlServerBatchError Error(int line, string procedure = "") => new(207, 16, 1, line, procedure, "Invalid column name 'x'.");

        [Theory]
        [InlineData("select 1", 1, 0)]
        [InlineData("a\n  b", 2, 4)]
        [InlineData("a\r\n\tb", 2, 4)]
        [InlineData("a\rb\nc", 2, 4)]
        [InlineData("a\n\nb", 2, 2)]
        [InlineData("a\n   \nb", 2, 5)]
        [InlineData("a", 0, null)]
        [InlineData("a", -1, null)]
        [InlineData("a", 2, null)]
        [InlineData("a\nb", 3, null)]
        public void A_line_is_its_first_character_that_isnt_blank(string text, int line, int? expected)
        {
            Assert.Equal(expected, SqlServerErrorPlace.OffsetOfLine(text, line));
        }

        [Theory]
        [InlineData("create procedure dbo.p2 as select 1", "p2")]
        [InlineData("CREATE PROC p AS SELECT 1", "p")]
        [InlineData("create or alter function [dbo].[My]] f]() returns int as begin return 1 end", "My] f")]
        [InlineData("alter view \"s\".\"v\"\"x\" as select 1", "v\"x")]
        [InlineData("-- note\n/* a /* nested */ b */\ncreate trigger dbo . t on dbo.x after insert as select 1", "t")]
        [InlineData("create procedure #tp as select 1", "#tp")]
        [InlineData("Create Or Alter Procedure smoke.dbo.p as select 1", "p")]
        [InlineData("create table dbo.t (id int)", null)]
        [InlineData("select 1", null)]
        [InlineData("create or replace procedure dbo.p as select 1", null)]
        [InlineData("create procedure", null)]
        [InlineData("exec dbo.p", null)]
        [InlineData("create procedure [dbo].[unclosed", null)]
        [InlineData("create2 procedure p as select 1", null)]
        public void The_module_a_batch_creates_is_named_as_SQL_Server_names_it(string text, string? expected)
        {
            Assert.Equal(expected, SqlServerErrorPlace.CreatedModuleName(text));
        }

        // index: the first character of the second line ("b" or a quote), as OffsetOfLine gives it.
        [Theory]
        [InlineData("select 'a\nb'", 10, true)]
        [InlineData("select 'it''s\nb'", 14, true)]
        [InlineData("select N'a\nb'", 11, true)]
        [InlineData("select 'a\n'", 10, true)]
        [InlineData("select 'unclosed\nb", 17, true)]
        [InlineData("select 'a'\nb", 11, false)]
        [InlineData("select 1\n'b'", 9, false)]
        [InlineData("-- it's\nb", 8, false)]
        [InlineData("/* it's /* nested */ still */\nb", 30, false)]
        [InlineData("select 1 -- it's\r'\nb'", 19, true)]
        [InlineData("select [it's]\nb", 14, false)]
        [InlineData("select \"it's\"\nb", 14, false)]
        public void A_line_can_start_inside_a_string(string text, int index, bool expected)
        {
            Assert.Equal(expected, SqlServerErrorPlace.InsideString(text, index));
        }

        [Fact]
        public void A_line_of_the_batch_is_placed_in_the_script()
        {
            const string script = "select 1\nGO\nselect 2\n  select x";
            var batch = SqlServerScriptSplitter.Split(script)[1];

            Assert.Equal(script.IndexOf("select x", StringComparison.Ordinal), SqlServerErrorPlace.OffsetInScript(Error(2), batch));
        }

        // Its line counts in the procedure's own text, which the user doesn't see.
        [Fact]
        public void An_error_inside_a_module_the_batch_calls_has_no_place()
        {
            var batch = SqlServerScriptSplitter.Split("exec dbo.p")[0];

            Assert.Null(SqlServerErrorPlace.OffsetInScript(Error(1, "dbo.p"), batch));
        }

        // SQL Server names the module being created bare, as written (checked); the match ignores case, as names do.
        [Fact]
        public void An_error_in_the_module_the_batch_creates_is_placed()
        {
            const string script = "-- new\ncreate procedure dbo.MyProc as\nselect x";
            var batch = SqlServerScriptSplitter.Split(script)[0];

            Assert.Equal(script.IndexOf("select x", StringComparison.Ordinal), SqlServerErrorPlace.OffsetInScript(Error(3, "myproc"), batch));
            Assert.Null(SqlServerErrorPlace.OffsetInScript(Error(3, "other"), batch));
        }

        // SQL Server counts an error in dynamic SQL in the string (checked: line 3 here). That line of the batch starts
        // inside the string, so there is no mark rather than a wrong one.
        [Fact]
        public void A_line_of_dynamic_SQL_that_falls_inside_its_string_has_no_place()
        {
            var batch = SqlServerScriptSplitter.Split("select 1\nexec ('select 1\nselect 2\nselect nosuch')")[0];

            Assert.Null(SqlServerErrorPlace.OffsetInScript(Error(3), batch));
        }

        // When the line falls outside the string, it is marked: SQL Server gives no way to tell (documented).
        [Fact]
        public void A_line_of_dynamic_SQL_outside_its_string_is_marked_on_that_line()
        {
            var batch = SqlServerScriptSplitter.Split("exec ('select nosuch')")[0];

            Assert.Equal(0, SqlServerErrorPlace.OffsetInScript(Error(1), batch));
        }
    }
}
