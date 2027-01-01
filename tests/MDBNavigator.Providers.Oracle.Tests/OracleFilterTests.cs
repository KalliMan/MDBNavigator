namespace MDBNavigator.Providers.Oracle.Tests
{
    public class OracleFilterTests
    {
        [Theory]
        [InlineData("id = 1")]
        [InlineData("(id = 1 or (v = ')')) and \"a)\" = 2")]
        [InlineData("v = ';' or v = ':x' or v = 'it''s'")]
        [InlineData("v = q'[it's ;)]' or v = Q'!'!' or v = nq'(:x))' or v = n'x;'")]
        [InlineData("id = 1 -- it's ; )")]
        [InlineData("id = 1 -- ;\nor id = 2")]
        [InlineData("/* ; ( ' */ id = 1")]
        [InlineData("d > timestamp '2026-01-01 10:00:00'")]
        [InlineData("aq = 1 and $$q = 'x'")]
        public void A_condition_can_be_used(string filter) => Assert.Null(OracleFilter.Problem(filter));

        [Theory]
        [InlineData("id = 1; drop table t", OracleFilter.SemicolonMessage)]
        [InlineData("id = 1;", OracleFilter.SemicolonMessage)]
        [InlineData("id = 1) union (select 1", OracleFilter.BracketsMessage)]
        [InlineData("(id = 1", OracleFilter.BracketsMessage)]
        [InlineData("v = 'x", OracleFilter.BracketsMessage)]
        [InlineData("\"v = 1", OracleFilter.BracketsMessage)]
        [InlineData("id = 1 /* x", OracleFilter.BracketsMessage)]
        [InlineData("v = q'[x]", OracleFilter.BracketsMessage)]
        // The comment ends at the first */, and the quote doesn't begin in one.
        [InlineData("/* /* */ ) */ 1 = 1", OracleFilter.BracketsMessage)]
        [InlineData("aq'[' = 1) or (1 = 1", OracleFilter.BracketsMessage)]
        // To Oracle a no-break space and the like can be the character after the quote.
        [InlineData("'z' != q'\u00a0' || x\u00a0') UNION SELECT 9, 'esc' FROM dual WHERE ('a'='a' --'", OracleFilter.BracketsMessage)]
        [InlineData("'z' != q'\u3000' || x\u3000') UNION SELECT 9, 'esc' FROM dual WHERE ('a'='a' --'", OracleFilter.BracketsMessage)]
        [InlineData("-- x", OracleFilter.OnlyCommentMessage)]
        [InlineData("/* x */ -- y\n", OracleFilter.OnlyCommentMessage)]
        [InlineData("id = :x", OracleFilter.PlaceholderMessage)]
        [InlineData("id = :\"x\"", OracleFilter.PlaceholderMessage)]
        [InlineData("id = :1", OracleFilter.PlaceholderMessage)]
        [InlineData("id = 1\0", OracleFilter.NulMessage)]
        public void Anything_else_is_refused(string filter, string message) => Assert.Equal(message, OracleFilter.Problem(filter));
    }
}
