namespace MDBNavigator.Providers.Oracle.Tests
{
    // When the app may ask for what a run printed (plan 2.21c). What it reads is in OracleErrorTests, on real servers.
    public class OracleOutputTests
    {
        // Reading is a statement of the same session, and these ask for the last one.
        [Theory]
        [InlineData("select * from table(dbms_xplan.display_cursor)", false)]
        [InlineData("select prev_sql_id from v$session", false)]
        [InlineData("select PREV_CHILD_NUMBER from v$session", false)]
        [InlineData("select 1 from dual", true)]
        public void Nothing_is_read_before_a_statement_that_asks_for_the_last_one(string next, bool expected)
            => Assert.Equal(expected, OracleOutput.MayRead(OracleScriptSplitter.Split(next).Statements[0]));

        [Fact]
        public void After_the_last_statement_it_is_read() => Assert.True(OracleOutput.MayRead(null));

        [Fact]
        public void Only_a_statement_that_can_print_is_asked_about()
        {
            var output = new OracleOutput();
            output.Expect(OracleStatementKind.Transaction);
            Assert.False(output.IsPending);
            output.Expect(OracleStatementKind.Query);
            Assert.True(output.IsPending);
        }
    }
}
