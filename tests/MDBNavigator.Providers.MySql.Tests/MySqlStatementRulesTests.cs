namespace MDBNavigator.Providers.MySql.Tests
{
    // When a statement may be stopped at the row limit, which statements keep the session as the splitter read it, and which
    // 0 is a count (plan 2.10b, decision 4 and 6).
    public class MySqlStatementRulesTests
    {
        private static readonly MySqlScriptRules Rules = new(BackslashEscapes: true, AnsiQuotes: false, IsMariaDb: false);

        // The last statement of the script: the one that is asked about.
        private static MySqlStatement Last(string script) => MySqlScriptSplitter.Split(script, Rules).Last();

        [Theory]
        [InlineData("select * from t")]
        [InlineData("select id from t1.2024")]
        [InlineData("select `count` from t")]
        [InlineData("select 1.5, (2)")]
        [InlineData("select count(*), if(a in (1,2), now(), cast(b as decimal(10,2))) from t where (a > 1) and exists (select 1)")]
        [InlineData("select row_number() over (partition by a order by b) from t")]
        [InlineData("with x as (select 1) select * from x")]
        [InlineData("table t")]
        [InlineData("values row(1)")]
        [InlineData("(select 1) union (select 2)")]
        [InlineData("select replace(a, 'x', 'y') from t")]
        [InlineData("select 'update' from t")]
        public void A_plain_read_may_be_stopped(string sql)
            => Assert.True(MySqlStatementRules.MayBeStopped(Last(sql)));

        [Theory]
        [InlineData("call p()")]
        [InlineData("execute s")]
        [InlineData("show tables")]
        [InlineData("explain select 1")]
        [InlineData("insert into t values (1) returning *")]
        [InlineData("with x as (select 1) delete from t")]
        [InlineData("select * from t for update")]
        [InlineData("select * from t for share")]
        [InlineData("select * from t lock in share mode")]
        [InlineData("select @a := 1")]
        [InlineData("select sql_calc_found_rows * from t")]
        [InlineData("select 1 /*! +1 */")]
        [InlineData("delimiter $$\nselect 1; insert into t values (1)")]
        [InlineData("")]
        public void Anything_else_may_not(string sql)
        {
            var statements = MySqlScriptSplitter.Split(sql, Rules);

            Assert.False(statements.Count > 0 && MySqlStatementRules.MayBeStopped(statements[^1]));
        }

        [Fact]
        public void More_than_500_names_may_not()
        {
            var columns = string.Join(", ", Enumerable.Range(0, 501).Select(i => "c" + i));

            Assert.False(MySqlStatementRules.MayBeStopped(Last($"select {columns} from t")));
        }

        // The runner looks the names up as parameters, and the driver doubles a backslash in them, which a server with
        // NO_BACKSLASH_ESCAPES reads as two: the view of that name wouldn't be found, so the rest is read.
        [Theory]
        [InlineData("select * from `a\\b`")]
        [InlineData("select * from `x`.`a\\b`")]
        public void A_name_with_a_backslash_may_not(string sql)
            => Assert.False(MySqlStatementRules.MayBeStopped(Last(sql)));

        // A function of the database's own may write, and the server undoes what it wrote when the statement is stopped.
        [Theory]
        [InlineData("select f(1)")]
        [InlineData("select f (1)")]
        [InlineData("select f /* x */ (1)")]
        [InlineData("select `f`(1)")]
        [InlineData("select \"f\"(1)")]
        [InlineData("select t1.f(1)")]
        [InlineData("select t1 . concat('a')")]
        [InlineData("select `concat`('a')")]
        [InlineData("select get_lock('a', 1)")]
        [InlineData("select nextval(s)")]
        // With a blank the server may take a stored function of the same name.
        [InlineData("select count (*) from t")]
        [InlineData("with x (a) as (select 1) select * from x")]
        public void A_call_of_a_name_that_is_not_on_the_list_may_not(string sql)
            => Assert.False(MySqlStatementRules.MayBeStopped(Last(sql)));

        [Theory]
        [InlineData("/* a, b */ -- c\nset @a = 1")]
        [InlineData("select 1")]
        [InlineData("begin")]
        [InlineData("start transaction")]
        [InlineData("use t2")]
        [InlineData("insert into t values (1)")]
        [InlineData("create table t (a int)")]
        [InlineData("set @a = 1")]
        [InlineData("SET\n@a = (select 1)")]
        public void A_statement_that_cannot_change_how_the_next_is_read_keeps_the_session(string sql)
            => Assert.True(MySqlStatementRules.KeepsSession(Last(sql)));

        [Theory]
        [InlineData("set @a = 1, sql_mode = ''")]
        [InlineData("set @@sql_mode = ''")]
        [InlineData("set sql_mode = ''")]
        [InlineData("/* set @a = 1 */ set role r")]
        [InlineData("set role r")]
        [InlineData("set names latin1")]
        [InlineData("set autocommit = 0")]
        [InlineData("call p()")]
        [InlineData("execute s")]
        [InlineData("do f()")]
        [InlineData("grant r to u")]
        [InlineData("/*!40101 set names utf8 */")]
        [InlineData("set statement sql_mode='' for select 1")]
        [InlineData("delimiter $$\nselect 1; set role r")]
        public void A_statement_that_can_change_it_does_not(string sql)
            => Assert.False(MySqlStatementRules.KeepsSession(Last(sql)));

        [Theory]
        [InlineData("update t set a = 1")]
        [InlineData("delete from t")]
        [InlineData("insert into t values (1)")]
        [InlineData("replace into t values (1)")]
        [InlineData("load data infile 'f' into table t")]
        [InlineData("with x as (select 1) update t set a = 1")]
        public void A_zero_is_a_count_for_statements_that_count_rows(string sql)
            => Assert.Equal(0, MySqlStatementRules.RecordsAffected(Last(sql), 0));

        [Theory]
        [InlineData("set @a = 1")]
        [InlineData("create table t (a int)")]
        [InlineData("call p()")]
        [InlineData("")]
        public void A_zero_is_no_count_for_anything_else(string sql)
        {
            var statement = MySqlScriptSplitter.Split(sql, Rules).LastOrDefault() ?? new MySqlStatement("", 1, 0, 0, [], new HashSet<string>(), false, false, false, false);

            Assert.Equal(-1, MySqlStatementRules.RecordsAffected(statement, 0));
        }

        [Fact]
        public void A_count_that_is_not_zero_stays()
        {
            Assert.Equal(3, MySqlStatementRules.RecordsAffected(Last("set @a = 1"), 3));
            Assert.Equal(-1, MySqlStatementRules.RecordsAffected(Last("update t set a = 1"), -1));
        }

        // "$$ x": x under DELIMITER $$, where a statement may hold several.
        private static MySqlStatement Parse(string sql)
            => sql.StartsWith("$$ ", StringComparison.Ordinal) ? Last("DELIMITER $$\n" + sql[3..] + "\n$$") : Last(sql);

        // Plan 2.10c, decision 5: asking for the warnings sets ROW_COUNT() to -1, so it isn't done when the next statement may read it.
        [Theory]
        [InlineData("insert into t values (1)", false, null)]
        [InlineData("insert into t values (1)", false, "select 1")]
        [InlineData("insert into t values (1)", false, "insert into t values (1)")]
        [InlineData("insert into t values (1)", false, "insert into t (a) values (1)")]
        [InlineData("insert into t values (1)", false, "insert ignore into `d b`.`t` (a) values (1)")]
        [InlineData("insert into t values (1)", false, "replace into t(a) select 1")]
        [InlineData("insert into t values (1)", false, "insert into t set a = 1")]
        [InlineData("insert into t values (1)", false, "update t set a = abs(1)")]
        [InlineData("insert into t values (1)", false, "create table t (id int(11), index ix (id))")]
        [InlineData("insert into t values (1)", false, "drop table if exists t")]
        [InlineData("insert into t values (1)", false, "alter table t add index ix (a)")]
        [InlineData("insert into t values (1)", false, "$$ create procedure p() begin select row_count(); call q(); end")]
        [InlineData("select 1", true, "select row_count()")]
        public void The_warnings_are_asked_for(string sql, bool hadResultSet, string? next)
        {
            Assert.True(MySqlStatementRules.MayAskForWarnings(Parse(sql), hadResultSet, next is null ? null : Parse(next)));
        }

        [Theory]
        [InlineData("insert into t values (1)", false, "select row_count()")]
        [InlineData("insert into t values (1)", false, "call p()")]
        [InlineData("insert into t values (1)", false, "execute s")]
        [InlineData("insert into t values (1)", false, "select f()")]
        [InlineData("insert into t values (1)", false, "set @a = f()")]
        [InlineData("insert into t values (1)", false, "do f()")]
        [InlineData("insert into t values (1)", false, "values (f())")]
        [InlineData("insert into t values (1)", false, "update log set n = rc()")]
        [InlineData("insert into t values (1)", false, "delete from t where a = f()")]
        [InlineData("insert into t values (1)", false, "insert into log(n) values (rc())")]
        [InlineData("insert into t values (1)", false, "insert into log values (rc())")]
        [InlineData("insert into t values (1)", false, "insert into log set n = rc()")]
        [InlineData("insert into t values (1)", false, "insert into user(a) values (rc())")]
        [InlineData("insert into t values (1)", false, "insert into log (n) select rc()")]
        [InlineData("insert into t values (1)", false, "create table x as select rc()")]
        [InlineData("insert into t values (1)", false, "set statement max_statement_time=1 for call p()")]
        [InlineData("insert into t values (1)", false, "$$ begin not atomic call p(); end")]
        [InlineData("call p()", true, "select row_count()")]
        [InlineData("set statement max_statement_time=1 for call p()", true, "select row_count()")]
        [InlineData("$$ select 1; insert into t values (1)", true, "select row_count()")]
        public void The_warnings_are_not_asked_for_when_the_next_statement_may_read_the_count(string sql, bool hadResultSet, string next)
        {
            Assert.False(MySqlStatementRules.MayAskForWarnings(Parse(sql), hadResultSet, Parse(next)));
        }

        [Theory]
        [InlineData("show warnings", true)]
        [InlineData("show errors", true)]
        [InlineData("show count(*) warnings", true)]
        [InlineData("get diagnostics @n = number", true)]
        [InlineData("show tables", false)]
        public void The_scripts_own_question_about_warnings_is_not_asked_again(string sql, bool expected)
            => Assert.Equal(expected, MySqlStatementRules.AsksForWarnings(Last(sql)));

        [Theory]
        [InlineData("select 1", true)]
        [InlineData("select 1 from dual", true)]
        [InlineData("select extract(year from '2020-01-01')", true)]
        [InlineData("call p()", true)]
        [InlineData("select a from t", false)]
        [InlineData("insert ignore into t values (999) returning a", false)]
        [InlineData("replace into t values (999) returning a", false)]
        public void MariaDB_keeps_old_warnings_through_a_statement_that_reads_no_table(string sql, bool expected)
            => Assert.Equal(expected, MySqlStatementRules.MayKeepOldWarnings(Last(sql)));
        // The server clears its list when these start, so "none" from the driver after one of them means none. Not for a text
        // with several statements, whose last may be one that keeps the list.
        [Theory]
        [InlineData("insert into t values (1)", true)]
        [InlineData("replace into t values (1)", true)]
        [InlineData("update t set a = 1", true)]
        [InlineData("delete from t", true)]
        [InlineData("load data infile 'f' into table t", true)]
        [InlineData("select 1", false)]
        [InlineData("set @a = 1", false)]
        [InlineData("call p()", false)]
        [InlineData("$$ insert into t values (1); set @a = 1", false)]
        public void Some_statements_clear_the_servers_list_of_warnings(string sql, bool expected)
            => Assert.Equal(expected, MySqlStatementRules.ClearsWarnings(Parse(sql)));

    }
}
