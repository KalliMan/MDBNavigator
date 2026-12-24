namespace MDBNavigator.Providers.Sqlite.Tests
{
    public class SqliteFilterTests
    {
        [Theory]
        [InlineData("id > 5 and (name like 'a%' or name is null)")]
        [InlineData("name = 'it''s; (fine'")]
        [InlineData("\"a;)\" = 1 and `b)` = 2 and [c;(] = 3")]
        [InlineData("id = 1 -- a comment; with )")]
        [InlineData("/* ; ) */ id = 1")]
        [InlineData("id in (select max(id) from t)")]
        [InlineData("id - -1 = 4 / 2")]
        public void One_condition_is_fine(string filter) => Assert.Null(SqliteFilter.Problem(filter));

        [Theory]
        [InlineData("1 = 1; delete from t", SqliteFilter.SemicolonMessage)]
        [InlineData("id = 1;", SqliteFilter.SemicolonMessage)]
        [InlineData("1) union select * from secret where (1", SqliteFilter.BracketsMessage)]
        [InlineData("(id = 1", SqliteFilter.BracketsMessage)]
        [InlineData("name = 'open", SqliteFilter.BracketsMessage)]
        [InlineData("\"open = 1", SqliteFilter.BracketsMessage)]
        [InlineData("[open = 1", SqliteFilter.BracketsMessage)]
        [InlineData("id = 1 /* open", SqliteFilter.BracketsMessage)]
        [InlineData("id = 1 /*/", SqliteFilter.BracketsMessage)]
        [InlineData("-- only this", SqliteFilter.OnlyCommentMessage)]
        [InlineData("/* only */ -- this", SqliteFilter.OnlyCommentMessage)]
        [InlineData("id = 1\0", SqliteFilter.ZeroMessage)]
        public void Anything_else_is_refused(string filter, string message) => Assert.Equal(message, SqliteFilter.Problem(filter));
    }
}
