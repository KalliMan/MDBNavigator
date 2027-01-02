using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // Oracle's errors in its own words, the app's hints and their place in the script (plan 2.21c). The driver's exception can't
    // be built outside the driver, so these go through the app's own; OracleErrorTests has the real ones.
    public class OracleErrorDescriberTests
    {
        private static readonly OracleErrorDescriber Describer = new();

        private static StatementStarted Started(int offset) => new() { StatementIndex = 0, StatementCount = 1, Line = 1, Offset = offset };

        [Fact]
        public void An_error_is_Oracles_own_text_and_the_hint_follows_it()
        {
            Assert.Equal("ORA-00942: no such table", Describer.Describe(new OracleStatementException("ORA-00942: no such table", 942)));
            Assert.Equal("ORA-01008: missing\nHINT: Write it.", Describer.Describe(new OracleStatementException("ORA-01008: missing", 1008, hint: "Write it.")));
        }

        [Fact]
        public void The_words_of_a_failed_connect_stay_as_they_are()
        {
            var exception = new OracleDatabaseException("The account is locked.", 28000);

            Assert.True(Describer.Recognises(exception));
            Assert.Equal("The account is locked.", Describer.Describe(exception));
        }

        [Fact]
        public void Another_exception_is_not_its_own()
        {
            Assert.False(Describer.Recognises(new InvalidOperationException()));
            Assert.False(Describer.IsCancellation(new InvalidOperationException()));
        }

        // The app's own time limit has the driver's number of a cancelled statement, and is a failure all the same.
        [Fact]
        public void A_cancelled_statement_is_a_stop_and_a_time_limit_is_none()
        {
            Assert.True(Describer.IsCancellation(new OracleStatementException("ORA-01013", 1013)));
            Assert.False(Describer.IsCancellation(new OracleDatabaseException("The statement was stopped after 1 second.", 1013)));
        }

        [Fact]
        public void The_place_counts_from_the_beginning_of_the_script()
        {
            const string script = "select 1 from dual;\nselect x from dual";

            Assert.Equal(27, Describer.OffsetInScript(new OracleStatementException("x", 904, 7), script, Started(20)));
            Assert.Equal(script.Length, Describer.OffsetInScript(new OracleStatementException("x", 904, 700), script, Started(20)));
            Assert.Null(Describer.OffsetInScript(new OracleStatementException("x", 1), script, Started(20)));
            Assert.Null(Describer.OffsetInScript(new InvalidOperationException(), script, Started(20)));
        }

        // | is the place that the server names.
        [Theory]
        [InlineData("begin null; end; |select 1 from dual", true)]
        [InlineData("create procedure p is begin null; end p; -- done\n/* and */ |insert into t values (1)", true)]
        [InlineData("begin null; end \"a b\"; |create table t (x number)", true)]
        [InlineData("begin null; end; |/ select 1 from dual", true)]
        [InlineData("begin if a then null; end if; |select 1 from dual", false)]
        [InlineData("begin null; end; |foo", false)]
        [InlineData("begin null; |select 1 from dual", false)]
        [InlineData("begin begin null; end; /* a */ x := 1 /* b */ |select 1 from dual", false)]
        // END; in a comment or in a text ends nothing, and what looks like one in q'[...]' hides none.
        [InlineData("begin\n  y := 1\n  -- the loop's end;\n  |select 1 into y from dual; end;", false)]
        [InlineData("begin x := 1 /* end; */ |select 1 into x from dual; end;", false)]
        [InlineData("begin x := 'end;' |select 1 into x from dual; end;", false)]
        [InlineData("begin x := q'[a' end; ]' |select 1 into x from dual; end;", false)]
        [InlineData("begin x := q'[it's]'; end; |select 1 from dual", true)]
        public void A_missing_slash_is_known(string text, bool expected)
        {
            var place = text.IndexOf('|', StringComparison.Ordinal);

            Assert.Equal(expected, OracleErrors.NeedsSlash("PLS-00103: Encountered the symbol \"X\"", text.Remove(place, 1), place));
            Assert.False(OracleErrors.NeedsSlash("PLS-00201: identifier 'X' must be declared", text.Remove(place, 1), place));
        }

        // An expression that looked for the END; took hours for the first, and half a minute for the second.
        [Fact]
        public void Many_comments_in_a_row_take_no_time()
        {
            var text = "begin begin null; end;" + string.Concat(Enumerable.Repeat("\n/* c */", 60)) + " x := (1 + select";

            Assert.False(OracleErrors.NeedsSlash("PLS-00103: Encountered the symbol \"SELECT\"", text, text.Length - "select".Length));
        }

        [Fact]
        public void Many_comments_that_say_end_take_no_time()
        {
            var text = "begin" + string.Concat(Enumerable.Repeat("\n-- end;", 100_000)) + "\nselect";
            var clock = System.Diagnostics.Stopwatch.StartNew();

            Assert.False(OracleErrors.NeedsSlash("PLS-00103: Encountered the symbol \"SELECT\"", text, text.Length - "select".Length));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
        }
    }
}
