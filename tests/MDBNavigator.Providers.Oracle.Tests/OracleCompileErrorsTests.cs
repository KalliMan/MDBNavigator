namespace MDBNavigator.Providers.Oracle.Tests
{
    // Which object a statement makes, and its mistakes as messages with their place in the script (plan 2.21c).
    public class OracleCompileErrorsTests
    {
        private const string NotDeclared = "PLS-00201: identifier 'NOSUCH' must be declared";

        private static OracleCompileErrors.Mistake Mistake(int line, int column, string text = NotDeclared, bool isWarning = false) => new(line, column, text, isWarning);

        private static IReadOnlyList<OracleMessage> Describe(string script, params OracleCompileErrors.Mistake[] mistakes)
        {
            var statement = OracleScriptSplitter.Split(script).Statements[^1];
            return OracleCompileErrors.Describe(OracleUnit.Read(statement.Text)!, mistakes, statement, script, "AL32UTF8");
        }

        // SourceStart: | in the text, -1 without one.
        [Theory]
        [InlineData("create |procedure p is begin null; end;", "procedure", null, "P")]
        [InlineData("CREATE OR REPLACE EDITIONABLE |FUNCTION a.\"b c\" return number is begin return 1; end;", "function", "A", "b c")]
        [InlineData("/* c */ create -- d\n or replace |package body x$1 is end;", "package body", null, "X$1")]
        [InlineData("create |package \"body\" is end;", "package", null, "body")]
        [InlineData("create |type t as object (x number)", "type", null, "T")]
        [InlineData("create |procedure if not exists p is begin null; end;", "procedure", null, "P")]
        [InlineData("create trigger t before insert on x for each row when (new.begin > 0) |declare y number; begin null; end;", "trigger", null, "T")]
        [InlineData("create trigger s.t for insert on x |compound trigger before statement is begin null; end before statement; end;", "trigger", "S", "T")]
        [InlineData("create or replace force view v as select 1 x from dual", "view", null, "V")]
        [InlineData("create no force editioning view s.v as select 1 x from dual", "view", "S", "V")]
        [InlineData("alter procedure p compile", "procedure", null, "P")]
        public void The_object_of_a_statement_is_known(string text, string kind, string? owner, string name)
        {
            var unit = OracleUnit.Read(text.Replace("|", "", StringComparison.Ordinal));

            Assert.NotNull(unit);
            Assert.Equal((kind, owner, name, text.IndexOf('|', StringComparison.Ordinal)), (unit.Kind, unit.Owner, unit.Name, unit.SourceStart));
        }

        [Theory]
        [InlineData("create table t (x number)")]
        [InlineData("create")]
        [InlineData("create procedure")]
        [InlineData("create or replace java source named a as class a {}")]
        [InlineData("begin null; end;")]
        [InlineData("create materialized view v as select 1 x from dual")]
        public void Another_statement_has_none(string text) => Assert.Null(OracleUnit.Read(text));

        [Fact]
        public void An_ALTER_can_compile_both_parts_of_a_package()
            => Assert.Equal(["PACKAGE", "PACKAGE BODY"], OracleUnit.Read("alter package p compile")!.Types);

        [Fact]
        public void A_mistake_has_its_place_in_the_script()
        {
            var messages = Describe("select 1 from dual;\r\ncreate or replace\r\n  procedure p is begin\r\n  /* ä€😀 */ nosuch(); end;", Mistake(2, 19));

            Assert.Equal(
            [
                new OracleMessage("WARNING", "The procedure P was created with 1 error."),
                new OracleMessage("ERROR", $"Line 4, column 14: {NotDeclared}")
            ], messages);
        }

        [Fact]
        public void What_only_repeats_a_mistake_is_left_out()
        {
            var messages = Describe("create procedure p is begin nosuch(); end;", Mistake(1, 24), Mistake(1, 24, "PL/SQL: Statement ignored"));

            Assert.Equal(2, messages.Count);
            // Alone it is all there is.
            Assert.Equal("Line 1, column 8: PL/SQL: Something", Describe("create procedure p is begin null; end;", Mistake(1, 1, "PL/SQL: Something"))[1].Text);
        }

        [Fact]
        public void Without_a_place_in_the_script_the_text_says_what_is_known()
        {
            Assert.Equal("ORA-00904: \"X\": invalid identifier", Describe("create force view v as select x from dual", Mistake(0, 0, "ORA-00904: \"X\": invalid identifier"))[1].Text);
            var compiled = Describe("alter procedure a.p compile", Mistake(3, 5));
            Assert.Equal("The procedure A.P was compiled with 1 error.", compiled[0].Text);
            Assert.Equal($"Line 3 of its text: {NotDeclared}", compiled[1].Text);
        }

        [Fact]
        public void Warnings_are_counted_only_without_errors()
        {
            const string script = "create procedure p is begin null; end;";

            Assert.Equal("The procedure P was created with 2 warnings.", Describe(script, Mistake(1, 1, "PLW-1", true), Mistake(1, 1, "PLW-2", true))[0].Text);
            Assert.Equal("The procedure P was created with 1 error.", Describe(script, Mistake(1, 1, "PLW-06002: Unreachable code", true), Mistake(1, 1))[0].Text);
            Assert.Equal(["WARNING", "WARNING", "ERROR"], Describe(script, Mistake(1, 1, "PLW-06002: Unreachable code", true), Mistake(1, 1)).Select(message => message.Severity));
        }

        [Fact]
        public void At_most_100_are_shown()
        {
            var messages = Describe("create procedure p is begin null; end;", [.. Enumerable.Repeat(Mistake(1, 1), 1101)]);

            Assert.Equal(102, messages.Count);
            Assert.Equal("The procedure P was created with 1,101 errors.", messages[0].Text);
            Assert.Equal("1,001 more messages not shown.", messages[^1].Text);
        }

        // Convert to… refuses a routine by the errors it gets, so warnings in front must not push them out.
        [Fact]
        public void An_error_behind_100_warnings_is_still_shown()
        {
            var messages = Describe("create procedure p is begin null; end;", [.. Enumerable.Repeat(Mistake(1, 1, "PLW-07203: a hint", true), 150), Mistake(1, 1, "PLS-00201: the error")]);

            Assert.Equal(102, messages.Count);
            Assert.Equal("ERROR", messages[^2].Severity);
            Assert.EndsWith("PLS-00201: the error", messages[^2].Text);
            Assert.Equal("51 more messages not shown.", messages[^1].Text);
        }

        [Fact]
        public void A_missing_slash_is_explained()
        {
            const string script = "create function f return number is begin return 1; end; select 1 from dual;";
            var column = script.IndexOf("select", StringComparison.Ordinal) - "create ".Length + 1;

            Assert.Equal(OracleErrors.SlashHint, Describe(script, Mistake(1, column, "PLS-00103: Encountered the symbol \"SELECT\""))[1].Hint);
        }

        [Fact]
        public void Nothing_found_is_nothing_said() => Assert.Empty(Describe("create procedure p is begin null; end;"));
    }
}
