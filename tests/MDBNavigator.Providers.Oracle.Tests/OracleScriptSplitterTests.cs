using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.Oracle.Tests
{
    // The splitter's rules (spec, "Running scripts"; plan 2.21b, section 5), as SQL*Plus and SQL Developer read a script.
    public class OracleScriptSplitterTests
    {
        // Every case also checks what the error places of 2.21c rely on: the text is where Offset says it is. EXEC has a block around
        // it, so there the text after the prefix begins at Offset.
        private static OracleScript Split(string script)
        {
            var parts = OracleScriptSplitter.Split(script);
            foreach (var statement in parts.Statements)
            {
                if (statement.PrefixLength == 0)
                {
                    Assert.Equal(statement.Text, script.Substring(statement.Offset, statement.Text.Length));
                }
                else
                {
                    Assert.Equal(script[statement.Offset], statement.Text[statement.PrefixLength]);
                }
            }
            return parts;
        }

        private static string[] Texts(string script) => Split(script).Statements.Select(statement => statement.Text).ToArray();

        private static string[] Kinds(string script) => Split(script).Statements.Select(statement => statement.Kind.ToString()).ToArray();

        [Fact]
        public void A_semicolon_ends_a_statement_and_is_not_sent()
        {
            var statements = Split("select 1 from dual;select 2 from dual").Statements;

            Assert.Equal(["select 1 from dual", "select 2 from dual"], statements.Select(statement => statement.Text));
            Assert.Equal([0, 19], statements.Select(statement => statement.Offset));
        }

        [Theory]
        [InlineData(";;")]
        [InlineData("  -- nothing\n")]
        public void Nothing_but_semicolons_and_comments_is_no_statement(string script)
            => Assert.Empty(Split(script).Statements);

        [Fact]
        public void A_semicolon_inside_quotes_or_comments_does_not_split()
            => Assert.Equal(2, Texts("select 'a;''b', q'[x;'y]', q'!;!', nq'{;}', \"a;b\" from dual /* ; */ -- ;\n; select 2 from dual").Length);

        [Fact]
        public void A_slash_inside_a_string_ends_nothing()
            => Assert.Single(Texts("select '\n/\n' from dual"));

        [Theory]
        [InlineData("\n")]
        [InlineData("\r\n")]
        public void A_block_keeps_its_semicolons_and_ends_at_a_slash(string end)
        {
            var parts = Split($"begin null; end;{end}/{end}select 1 from dual{end}/");

            Assert.Equal(["begin null; end;", "select 1 from dual"], parts.Statements.Select(statement => statement.Text));
            Assert.Equal([OracleStatementKind.Block, OracleStatementKind.Query], parts.Statements.Select(statement => statement.Kind));
            Assert.Equal([1, 3], parts.Statements.Select(statement => statement.Line));
            Assert.Empty(parts.Notes);
        }

        [Fact]
        public void Only_a_slash_ends_a_block()
            => Assert.Single(Texts("begin null; end; select 1 from dual;"));

        [Theory]
        [InlineData("<<a>> begin null; end;\n/")]
        [InlineData("declare x number; begin null; end;")]
        public void A_label_and_declare_begin_a_block(string script)
            => Assert.Equal(["Block"], Kinds(script));

        [Theory]
        [InlineData("create or replace editionable procedure p is begin null; end;")]
        [InlineData("create or replace editionable function f return number is begin return 1; end;")]
        [InlineData("create or replace editionable package p is procedure q; end;")]
        [InlineData("create or replace editionable package body p is procedure q is begin null; end; end;")]
        [InlineData("create or replace editionable trigger t before insert on x begin null; end;")]
        [InlineData("create or replace editionable type t as object (a number; b number);")]
        [InlineData("create or replace editionable type body t is member procedure q is begin null; end; end;")]
        [InlineData("create or replace and compile java source named x as class a { int a; int b; }")]
        public void A_unit_of_code_ends_at_a_slash(string unit)
        {
            var parts = Split($"{unit}\n/\nselect 1 from dual;");

            Assert.Equal([unit, "select 1 from dual"], parts.Statements.Select(statement => statement.Text));
            Assert.Equal(OracleStatementKind.Other, parts.Statements[0].Kind);
        }

        [Fact]
        public void A_table_and_a_view_end_at_their_semicolon()
            => Assert.Equal(2, Texts("create table t (x number); create view v as select 1 x from dual;").Length);

        [Fact]
        public void A_query_with_a_function_of_its_own_ends_at_a_slash_and_its_last_semicolon_is_not_sent()
        {
            var statement = Assert.Single(Split("with function f(x number) return number is begin return x+1; end; select f(1) from dual;\n/").Statements);

            Assert.Equal("with function f(x number) return number is begin return x+1; end; select f(1) from dual", statement.Text);
            Assert.Equal(OracleStatementKind.Query, statement.Kind);
        }

        [Fact]
        public void A_query_called_function_is_no_function()
            => Assert.Equal(2, Texts("with function as (select 1 x from dual) select * from function; select 3 from dual").Length);

        [Fact]
        public void A_function_of_its_own_further_inside_a_statement_counts_too()
        {
            var view = Split("create view v as with function f return number is begin return 1; end; select f x from dual;\n/\nselect 2 from dual").Statements;
            var insert = Split("insert into t with function \"F\" return number is begin return 1; end; select f from dual;\n/").Statements;

            Assert.Equal(2, view.Count);
            Assert.Equal(OracleStatementKind.Other, view[0].Kind);
            Assert.EndsWith("select f x from dual", view[0].Text);
            var only = Assert.Single(insert);
            Assert.Equal(OracleStatementKind.Change, only.Kind);
            Assert.EndsWith("select f from dual", only.Text);
        }

        [Theory]
        [InlineData("select 1 from t start with function is null connect by prior a = b; select 2 from dual")]
        [InlineData("create view v as with function as (select 1 x from dual) select * from function; select 2 from dual")]
        public void Start_with_and_a_query_called_function_define_no_function(string script)
            => Assert.Equal(2, Texts(script).Length);

        [Fact]
        public void Java_with_semicolons_stays_whole()
            => Assert.Single(Texts("create or replace and resolve noforce java source named x as class a { int a; int b; }\n/"));

        [Fact]
        public void A_comment_after_the_last_semicolon_of_a_query_with_a_function_is_left_out_with_it()
        {
            var statement = Assert.Single(Split("with function f return number is begin return 1; end; select f from dual; -- x\n/* y; */\n/").Statements);

            Assert.Equal("with function f return number is begin return 1; end; select f from dual", statement.Text);
        }

        [Theory]
        [InlineData("create mle module m language javascript as\n// don't\nexport function f() {}")]
        [InlineData("create java source named x as\n// don't\nclass a { char c = '\"'; }")]
        public void An_apostrophe_in_java_or_javascript_opens_no_string(string unit)
            => Assert.Equal([unit, "insert into r values (1)"], Texts($"{unit}\n/\ninsert into r values (1);"));

        [Theory]
        [InlineData("set /* x */ transaction read only")]
        [InlineData("set\n-- x\ntransaction read only")]
        public void Set_transaction_is_known_past_comments_and_line_breaks(string script)
        {
            var parts = Split(script);

            Assert.Equal(OracleStatementKind.Transaction, Assert.Single(parts.Statements).Kind);
            Assert.Empty(parts.Notes);
        }

        // Each line was once read again for every line after it.
        [Fact]
        public void Many_lines_that_a_hyphen_carries_on_are_read_once()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();

            var parts = Split("set x -\n" + string.Concat(Enumerable.Repeat("-\n", 200_000)) + "x\nselect 1 from dual");

            Assert.Single(parts.Statements);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Took {clock.Elapsed}.");
        }

        [Theory]
        [InlineData("(select 1 from dual) union (select 2 from dual)")]
        [InlineData("lock table a in share mode")]
        public void A_query_in_brackets_and_a_lock_count_as_queries(string script)
            => Assert.Equal(["Query"], Kinds(script));

        [Theory]
        [InlineData("insert into t values (1)")]
        [InlineData("update t set a = 1")]
        [InlineData("delete from t")]
        [InlineData("merge into t using s on (t.a = s.a) when matched then update set t.b = 1")]
        [InlineData("explain plan for select 1 from dual")]
        public void Statements_that_a_commit_saves_are_changes(string script)
            => Assert.Equal(["Change"], Kinds(script));

        [Theory]
        [InlineData("commit", true)]
        [InlineData("commit work", true)]
        [InlineData("rollback to a", false)]
        [InlineData("savepoint a", false)]
        [InlineData("set transaction read only", false)]
        public void A_statement_of_a_transaction_gives_the_script_its_own(string script, bool isCommit)
        {
            var parts = Split(script);

            var statement = Assert.Single(parts.Statements);
            Assert.Equal(OracleStatementKind.Transaction, statement.Kind);
            Assert.Equal(isCommit, statement.IsCommit);
            Assert.True(parts.HasOwnTransaction);
        }

        [Theory]
        [InlineData("begin commit; end;")]
        [InlineData("set role none")]
        [InlineData("set constraints all deferred")]
        public void A_commit_in_a_block_and_the_other_set_statements_give_no_transaction(string script)
        {
            var parts = Split(script);

            Assert.Single(parts.Statements);
            Assert.False(parts.HasOwnTransaction);
        }

        [Theory]
        [InlineData("exec p(1)")]
        [InlineData("EXECUTE p(1);")]
        public void Exec_runs_as_a_block(string script)
        {
            var statement = Assert.Single(Split(script).Statements);

            Assert.Equal("BEGIN p(1);\nEND;", statement.Text);
            Assert.Equal(6, statement.PrefixLength);
            Assert.Equal(OracleStatementKind.Block, statement.Kind);
        }

        [Fact]
        public void A_comment_after_exec_does_not_swallow_the_end_of_the_block()
            => Assert.Equal(["BEGIN p(1); -- done;\nEND;"], Texts("exec p(1); -- done"));

        [Fact]
        public void A_hyphen_carries_exec_on_and_is_a_blank()
        {
            var texts = Texts("exec p(1, -\n2)\nselect 1 from dual");

            Assert.Equal(["BEGIN p(1,  \n2);\nEND;", "select 1 from dual"], texts);
        }

        [Theory]
        [InlineData("exec")]
        [InlineData("exec ;")]
        public void Exec_without_a_statement_is_refused(string script)
        {
            var refused = Assert.Throws<InvalidScriptException>(() => OracleScriptSplitter.Split(script));

            Assert.Equal("Line 1: EXEC without a statement.", refused.Message);
        }

        [Fact]
        public void Prompt_ends_with_its_line_and_writes_a_message()
        {
            var parts = Split("prompt a -----\nselect 1 from dual");

            Assert.Equal(2, Assert.Single(parts.Statements).Line);
            var note = Assert.Single(parts.Notes);
            Assert.Equal((0, OracleScriptSplitter.Prompt, "a -----"), (note.Before, note.Severity, note.Message));
        }

        [Fact]
        public void Rem_ends_with_its_line_and_says_nothing()
        {
            var parts = Split("rem it's -\nselect 1 from dual");

            Assert.Single(parts.Statements);
            Assert.Empty(parts.Notes);
        }

        [Fact]
        public void Set_and_show_errors_are_skipped_with_one_message()
        {
            var parts = Split("set define off\nset serveroutput on\nselect 1 from dual;\nshow errors");

            Assert.Single(parts.Statements);
            var note = Assert.Single(parts.Notes);
            Assert.Equal((0, OracleScriptSplitter.Note), (note.Before, note.Severity));
            Assert.Equal("Skipped lines 1, 2 and 4: SET and SHOW ERRORS are commands of SQL*Plus and mean nothing here.", note.Message);
        }

        [Fact]
        public void Slashes_after_statements_that_have_ended_are_named_once()
        {
            var parts = Split(string.Join('\n', Enumerable.Repeat("select 1 from dual;\n/", 7)));

            Assert.Equal(7, parts.Statements.Count);
            Assert.Equal("The / in lines 2, 4, 6, 8, 10 and 2 more did nothing: the statement before it had already ended at its semicolon. "
                + "SQL*Plus would run that statement a second time.", Assert.Single(parts.Notes).Message);
        }

        [Theory]
        [InlineData("select 1 from dual;\n@x.sql", 2, "@")]
        [InlineData("desc t", 1, "DESC")]
        [InlineData("spool x", 1, "SPOOL")]
        [InlineData("define a=1", 1, "DEFINE")]
        [InlineData("whenever sqlerror exit", 1, "WHENEVER")]
        [InlineData("!ls", 1, "!")]
        [InlineData("r", 1, "R")]
        public void Another_command_of_sql_plus_is_refused_with_its_line(string script, int line, string command)
        {
            var refused = Assert.Throws<InvalidScriptException>(() => OracleScriptSplitter.Split(script));

            Assert.Equal($"Line {line}: {command} is a command of SQL*Plus, not of the server, and this app doesn't have it. Nothing was run.", refused.Message);
        }

        [Theory]
        [InlineData("delete from t")]
        [InlineData("savepoint a")]
        [InlineData("rename a to b")]
        [InlineData("comment on table t is 'x'")]
        [InlineData("call p()")]
        [InlineData("revoke x from y")]
        [InlineData("analyze table t compute statistics")]
        public void A_statement_that_looks_like_a_command_is_not_refused(string script)
            => Assert.Equal([script], Texts(script));

        [Theory]
        [InlineData("select 'open")]
        [InlineData("select /* open")]
        [InlineData("select q'[open")]
        public void An_unclosed_comment_or_string_takes_the_rest_of_the_script(string script)
            => Assert.Single(Texts(script));
    }
}
