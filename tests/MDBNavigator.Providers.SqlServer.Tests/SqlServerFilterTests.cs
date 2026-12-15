namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The Edit Data tab's filter stands between WHERE ( and ): a text that could leave those parentheses is refused.
    public class SqlServerFilterTests
    {
        [Theory]
        [InlineData("id > 1")]
        [InlineData("id IN (SELECT k FROM t WHERE (a = 1 OR b = 2))")]
        [InlineData("name = 'a;)''(' OR [a]];)] = 1 OR \"b;)\"\")\" = 2")]
        [InlineData("id = 1 -- ) ; ' [")]
        [InlineData("id = 1 -- )\r\nAND (b = 2)")]
        [InlineData("id /* ) ; /* ' */ ( */ = 1")]
        [InlineData("a - -1 = 4 / 2 * 1")]
        [InlineData("[openquery] = 'OPENROWSET' -- OPENDATASOURCE")]
        public void One_condition_is_taken(string filter)
        {
            Assert.Null(SqlServerFilter.Problem(filter));
        }

        [Theory]
        // T-SQL needs no semicolon between two statements.
        [InlineData("1 = 1) DELETE FROM t SELECT (1", "parentheses")]
        [InlineData("1 = 1) COMMIT DELETE FROM t SELECT 1 FROM t WHERE (1 = 1", "parentheses")]
        // The comment ends at the line break, so what follows counts.
        [InlineData("1 = 1 -- x\n) DELETE FROM t --", "parentheses")]
        [InlineData("1 = 1 -- x\r) DELETE FROM t --", "parentheses")]
        // The inner comment is closed, the outer isn't: what looks like code after it is not.
        [InlineData("1 = 1 /* /* */", "isn't closed")]
        [InlineData("(id = 1", "parentheses")]
        [InlineData("name = 'x", "isn't closed")]
        [InlineData("[name = 1", "isn't closed")]
        [InlineData("\"name = 1", "isn't closed")]
        [InlineData("id = 1;", "semicolon")]
        [InlineData("id = 1; DROP TABLE t", "semicolon")]
        [InlineData("id = 1 \0", "NUL")]
        public void Anything_that_could_leave_the_parentheses_is_refused(string filter, string problem)
        {
            Assert.Contains(problem, SqlServerFilter.Problem(filter));
        }

        // They reach another server or a file, where our rollback undoes nothing.
        [Theory]
        [InlineData("EXISTS (SELECT 1 FROM OPENQUERY(other, 'DELETE FROM t') q)", "OPENQUERY")]
        [InlineData("id IN (SELECT id FROM openrowset(BULK '/x', SINGLE_CLOB) f)", "OPENROWSET")]
        [InlineData("id IN (SELECT id FROM OpenDataSource/* */('MSOLEDBSQL', 'x').a.b.c)", "OPENDATASOURCE")]
        public void A_filter_that_reaches_out_of_the_server_is_refused(string filter, string word)
        {
            Assert.Equal($"The filter can't have {word} in it.", SqlServerFilter.Problem(filter));
        }
    }
}
