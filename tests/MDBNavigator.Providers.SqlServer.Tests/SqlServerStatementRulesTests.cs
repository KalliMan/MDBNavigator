namespace MDBNavigator.Providers.SqlServer.Tests
{
    // When a batch may be cancelled at the row limit (spec "Running scripts", Limits), mirroring PostgresStatementRulesTests.
    public class SqlServerStatementRulesTests
    {
        private static SqlServerBatch Parse(string sql) => SqlServerScriptSplitter.Split(sql)[0];

        [Theory]
        [InlineData("SELECT * FROM t")]
        [InlineData("select 1")]
        [InlineData("select top (10) a from t order by a")]
        [InlineData("WITH c AS (SELECT 1 v) SELECT v FROM c")]
        [InlineData(";with c as (select 1 v) select v from c")]
        [InlineData("select 1 union all select 2")]
        [InlineData("select * from t where id in (select id from u)")]
        [InlineData("-- read\nselect * from t;")]
        [InlineData("select a from t order by a offset 10 rows fetch next 5 rows only")]
        public void One_plain_select_outside_a_transaction_can_be_cancelled(string sql)
        {
            Assert.True(SqlServerStatementRules.CanCancelAtRowLimit(Parse(sql), inTransaction: false));
        }

        [Theory]
        [InlineData("DROP DATABASE shop", true)]
        [InlineData("drop database if exists shop", true)]
        [InlineData("-- rename it\nAlter  Database shop MODIFY NAME = shop_new", true)]
        [InlineData("IF 1 = 1\n    DROP\n    DATABASE shop", true)]
        [InlineData("DROP TABLE t", false)]
        [InlineData("ALTER TABLE t ADD c int", false)]
        [InlineData("CREATE DATABASE shop", false)]
        [InlineData("SELECT 'drop database shop'", false)]
        public void The_pools_are_emptied_before_a_database_is_dropped_or_altered(string sql, bool expected)
        {
            Assert.Equal(expected, SqlServerStatementRules.NeedsEmptyPools(Parse(sql)));
        }

        [Theory]
        [InlineData("SELECT * FROM t")]
        [InlineData("WITH c AS (SELECT 1 v) SELECT v FROM c")]
        public void Nothing_is_cancelled_inside_a_transaction(string sql)
        {
            Assert.False(SqlServerStatementRules.CanCancelAtRowLimit(Parse(sql), inTransaction: true));
        }

        [Theory]
        [InlineData("select 1; select 2")]
        [InlineData("select * from a select * from b")]
        [InlineData("(select 1) union (select 2)")]
        [InlineData("declare @n int = 5; select top (@n) * from t")]
        [InlineData("exec p")]
        [InlineData("waitfor delay '00:00:01'; select 1")]
        public void A_batch_that_is_not_one_select_is_read_to_its_end(string sql)
        {
            Assert.False(SqlServerStatementRules.CanCancelAtRowLimit(Parse(sql), inTransaction: false));
        }

        // The spec's words (INSERT, UPDATE, DELETE, MERGE, INTO, EXEC, EXECUTE, BEGIN, COMMIT) and the plan's additions.
        [Theory]
        [InlineData("select * from t; insert into u values (1)")]
        [InlineData("select * from t; update u set a = 1")]
        [InlineData("select * from t; delete from u")]
        [InlineData("select * from t; merge u using t on 1 = 0 when not matched then insert values (1);")]
        [InlineData("select * into #copy from t")]
        [InlineData("select * from t; exec p")]
        [InlineData("select * from t; execute p")]
        [InlineData("with c as (select 1 v) select v from c; begin tran")]
        [InlineData("select * from t; commit")]
        [InlineData("select * from t; rollback")]
        [InlineData("select * from t; set xact_abort on")]
        [InlineData("select * from t; drop table u")]
        [InlineData("select * from t; truncate table u")]
        [InlineData("select * from t; print 'done'")]
        [InlineData("select * from t; raiserror('x', 16, 1)")]
        [InlineData("select * from t; throw 50000, 'x', 1")]
        [InlineData("select * from t; use master")]
        [InlineData("select * from t; fetch next from c")]
        [InlineData("select * from t; readtext t.c @p 0 10")]
        [InlineData("select * from t; open c")]
        [InlineData("select * from t; close c")]
        [InlineData("select * from t; deallocate c")]
        [InlineData("select * from t; open symmetric key k decryption by certificate c")]
        [InlineData("select * from t; add signature to p by certificate c")]
        [InlineData("select * from t; end conversation @h")]
        public void A_select_followed_by_a_word_that_changes_something_is_read_to_its_end(string sql)
        {
            Assert.False(SqlServerStatementRules.CanCancelAtRowLimit(Parse(sql), inTransaction: false));
        }

        // A cursor is global by default: declared in one batch, opened in a later one, fetched from in a third. A cancel at
        // the row limit of the middle batch would skip its OPEN, and the third batch would fail with "Cursor is not open".
        [Fact]
        public void A_batch_that_opens_a_cursor_declared_earlier_is_read_to_its_end()
        {
            var batches = SqlServerScriptSplitter.Split("declare c cursor global for select 42 as v\nGO\nselect a.object_id from sys.all_objects a cross join sys.all_objects b; open c\nGO\nfetch next from c");

            Assert.False(SqlServerStatementRules.CanCancelAtRowLimit(batches[1], inTransaction: false));
        }

        [Fact]
        public void Every_word_of_the_list_stops_the_cancel()
        {
            Assert.All(SqlServerScriptSplitter.NonReadingWords, word =>
                Assert.False(SqlServerStatementRules.CanCancelAtRowLimit(Parse($"select * from t {word.ToLowerInvariant()}"), inTransaction: false)));
        }
    }
}
