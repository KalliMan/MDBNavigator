using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Oracle;

namespace MDBNavigator.API.Tests
{
    // The proof that the scripts are right; mirrors MySqlScriptRoundTripTests: the objects of one schema are scripted, the scripts run in an
    // empty one the way the app runs them, and the scripts of both are the same. Directly with the provider's client. Each test has users of its
    // own, which go with the container: the pool keeps their sessions, and a user who is signed in can't be dropped.
    // The slow facts wait for Oracle, which takes 15 to 25 seconds to read its own query for a table with a LOB and for a materialized view, on
    // these small servers nearly every time. Written once, run against Oracle Free and XE.
    public abstract class OracleScriptRoundTripTests : IAsyncLifetime
    {
        private const string MoreTriggers = "-- The table has more than this script makes: triggers TP.\n";

        // Run by the app. In both schemas.
        private const string Before = """
            create sequence own_sq;
            create type point_t as object (x number, y number);
            /
            """;

        private string Objects => $$"""
            create table parent (id number(10) primary key, n varchar2(60 char) default 'it''s "{{Source}}"."N"; -- x', constraint uq_n unique (n));
            comment on table parent is 'tab''le; -- "{{Source}}".x /* y */';
            comment on column parent.n is 'two
            lines';
            create index ix_parent on parent (lower(n), id desc);
            create index ix_hidden on parent (n, id) invisible;
            create trigger tp before insert on parent for each row begin null; end;
            /
            create table child (id number generated always as identity (start with 5) primary key, pid number(10), v as (pid * 2), q number default own_sq.nextval,
              constraint fk1 foreign key (pid) references parent (id) on delete cascade);
            create table only_id (id number generated always as identity);
            create table all_types (id number(10), c clob, b blob, l long, r raw(16), t timestamp(3) with time zone default systimestamp, i interval day(3) to second(4), x xmltype,
              p point_t, f float, bd binary_double default 1.5, hid number invisible, nc nvarchar2(10), rid rowid, d date default date '2020-01-01', constraint ck check (id > 0 and nc <> 'a;b'));
            create table parts (a number not null, b date) partition by range (a) (partition p0 values less than (10), partition p1 values less than (maxvalue));
            create index ix_parts on parts (b) local;
            create table own_index (id number, constraint pk_own primary key (id) using index (create index ix_own on own_index (id)));
            create table "a.b c'd;e$$?@xé漢\z" ("c;1" number, "Größe" number, "ORDER" number, constraint "Pk.1" primary key ("c;1"));
            create table "{{Source}}" (id number primary key);
            create procedure plain (a number, b out varchar2) is x number := 5; begin b := 'it''s ; "' || q'[a;b']'; /* ; */ end; -- c
            /
            create noneditionable procedure noned is
            begin
              null;
            end;
            /
            create function "f.b c;d漢" return number deterministic is begin return 1; end;
            /
            create procedure {{Source}}.with_owner is begin null; end;
            /
            create package only_spec as x number := 1; end;
            /
            create package both as procedure p; end both;
            /
            create package body both as procedure p is begin null; end; begin null; end both;
            /
            create view plain_view as select id as x, n from parent where n <> 'a;b' -- tail
            ;
            comment on table plain_view is 'view''s; -- c';
            comment on column plain_view.x is 'the x';
            create trigger {{Source}}.tv instead of insert on "{{Source}}".plain_view begin null; end;
            /
            create trigger "a last" instead of insert on plain_view follows tv begin null; end;
            /
            create trigger "tv 2" instead of delete on plain_view declare s varchar2(10) := 'a;b'; begin null; end;
            /
            alter trigger tv disable;
            create view col_view (a, "b c", h invisible) as select id, n, id from parent with check option;
            create noneditionable view fn_view bequeath current_user as with function f(a number) return number is begin return a + 1; end; select f(id) z from parent
            /
            create view ob_view of point_t with object identifier (x) as select id, id from parent;
            comment on table ob_view is 'of a type';
            create trigger to_v instead of insert on ob_view begin null; end;
            /
            create materialized view plain_mv refresh complete on demand as select id, n from parent;
            create index ix_mv on plain_mv (n);
            create materialized view log on parent with primary key, rowid;
            create materialized view rowid_mv refresh fast on demand with rowid as select id, n from parent;
            create index ix_rowid on rowid_mv (n);
            comment on column plain_mv.n is 'col';
            """;

        private static readonly string[] Routines = ["PLAIN", "NONED", "WITH_OWNER", "f.b c;d漢"];
        private static readonly string[] Packages = ["ONLY_SPEC", "BOTH"];
        private static readonly string[] Views = ["PLAIN_VIEW", "COL_VIEW", "FN_VIEW", "OB_VIEW"];

        private readonly OracleServerFixture _fixture;

        protected OracleScriptRoundTripTests(OracleServerFixture fixture)
        {
            _fixture = fixture;
            var id = fixture.NextId();
            (Source, Target, Reader) = ($"SCRIPTS_SOURCE{id}", $"SCRIPTS_TARGET{id}", $"SCRIPTS_READER{id}");
        }

        protected string Source { get; }
        private string Target { get; }
        // May read a few of the source's objects.
        private string Reader { get; }

        public async Task InitializeAsync()
        {
            await _fixture.RunAsSystemAsync(string.Concat(new[] { Source, Target }.Select(user =>
                $"create user {user} identified by \"{OracleServerFixture.UserPassword}\" quota unlimited on users;\n"
                + $"grant create session, create table, create view, create procedure, create trigger, create sequence, create type, create materialized view to {user};\n"))
                + $"create user {Reader} identified by \"{OracleServerFixture.UserPassword}\";\ngrant create session to {Reader};\n");
            await RunAsync(Source, Before + "\n" + Objects);
            await RunAsync(Target, Before);
        }

        public Task DisposeAsync() => Task.CompletedTask;

        protected Task<OracleClient> ConnectAsync(string user, string? schema = null) => _fixture.OpenAsync(user, OracleServerFixture.UserPassword, schema: schema);

        // A run of the app: a connection of its own. Returns how many statements ran and how many rows came. What was made with mistakes in it is no
        // error of the run, only a message.
        protected async Task<(int Statements, int Rows)> RunAsync(string user, string script)
        {
            await using var client = await ConnectAsync(user);
            var (statements, rows) = (0, 0);
            var mistakes = new List<string>();
            await foreach (var item in client.Queries.StreamQuery(script, 100, onNotice: notice => { if (notice.Severity == "ERROR") { mistakes.Add(notice.Message); } }))
            {
                statements += item is StatementFinished ? 1 : 0;
                rows += item is QueryBatch batch ? batch.Rows.Count() : 0;
            }
            Assert.True(mistakes.Count == 0, $"{string.Join("\n", mistakes)}\n{script}");
            return (statements, rows);
        }

        // What a script leaves out is missing in the script of its result too. So the server is asked: 0 when both schemas have the same rows.
        // Without the names Oracle made up.
        private async Task CheckSameAsync(string rows)
        {
            var (from, to) = (string.Format(rows, Source), string.Format(rows, Target));
            Assert.NotEqual(0, await _fixture.ScalarAsync($"select count(*) from ({from})"));
            Assert.Equal(0, await _fixture.ScalarAsync($"select count(*) from (({from} minus {to}) union all ({to} minus {from}))"));
        }

        private const string Indexes = "select table_name, index_name, index_type, uniqueness, visibility, status from dba_indexes where owner = '{0}' and generated = 'N' and table_name in (";
        private const string ViewTriggers = "select trigger_name, table_name, triggering_event, status, case when table_owner = owner then 'own' end place from dba_triggers "
            + "where owner = '{0}' and base_object_type = 'VIEW'";

        // Each kind of table by itself: Oracle can take half a minute for the first of a kind, and no test may be silent for long.
        [Theory]
        [InlineData("PARENT", "CHILD", "ONLY_ID", "OWN_INDEX")]
        [InlineData("ALL_TYPES", "a.b c'd;e$$?@xé漢\\z")]
        [InlineData("PARTS")]
        public async Task The_scripts_make_the_same_tables_in_another_schema(params string[] tables)
        {
            await using var source = await ConnectAsync(Source);
            await using var target = await ConnectAsync(Target);

            foreach (var name in tables)
            {
                var script = await source.Scripts.GetCreateTableScript(Source, name);
                Assert.True((await RunAsync(Target, script)).Statements > 0, $"{name}: {script}");
                Assert.Equal(script.Replace(MoreTriggers, ""), await target.Scripts.GetCreateTableScript(Target, name));
            }
            await CheckSameAsync(Indexes + string.Join(", ", tables.Where(table => table != "ONLY_ID").Select(table => $"'{table.Replace("'", "''")}'")) + ")");
        }

        [Fact]
        public async Task The_scripts_make_the_same_objects_in_another_schema()
        {
            await using var source = await ConnectAsync(Source);
            await using var target = await ConnectAsync(Target);
            var (from, to) = ((IPackageScriptGenerator)source.Scripts, (IPackageScriptGenerator)target.Scripts);
            await RunAsync(Target, "create table parent (id number(10) primary key, n varchar2(60 char));");

            async Task CheckAsync(string name, Func<IPackageScriptGenerator, string, Task<string>> ask)
            {
                var script = await ask(from, Source);
                Assert.True((await RunAsync(Target, script)).Statements > 0, $"{name}: {script}");
                Assert.Equal(script, await ask(to, Target));
            }

            foreach (var name in Routines)
            {
                await CheckAsync(name, (scripts, schema) => scripts.GetProcedureDefinition(schema, name));
            }
            foreach (var name in Packages)
            {
                await CheckAsync(name, (scripts, schema) => scripts.GetPackageDefinition(schema, name));
            }
            foreach (var name in Views)
            {
                await CheckAsync(name, (scripts, schema) => scripts.GetViewDefinition(schema, name));
            }
            await CheckSameAsync(ViewTriggers);
            Assert.Equal(0, await _fixture.ScalarAsync($"select count(*) from dba_objects where owner = '{Target}' and status = 'INVALID'"));
        }

        // Replaced by their own scripts, they lose nothing: Oracle drops a view's triggers and comments with the old view.
        [Fact]
        public async Task A_definition_runs_in_its_own_schema()
        {
            await using var source = await ConnectAsync(Source);
            var scripts = (IPackageScriptGenerator)source.Scripts;

            async Task CheckAsync(Func<Task<string>> ask)
            {
                var script = await ask();
                await RunAsync(Source, script);
                Assert.Equal(script, await ask());
            }

            foreach (var name in Views)
            {
                await CheckAsync(() => scripts.GetViewDefinition(Source, name));
            }
            foreach (var name in Routines)
            {
                await CheckAsync(() => scripts.GetProcedureDefinition(Source, name));
            }
            await CheckAsync(() => scripts.GetPackageDefinition(Source, "BOTH"));

            Assert.Equal(4, await _fixture.ScalarAsync($"select count(*) from dba_triggers where owner = '{Source}' and base_object_type = 'VIEW'"));

            var view = await scripts.GetViewDefinition(Source, "PLAIN_VIEW");
            Assert.Equal("CREATE OR REPLACE VIEW PLAIN_VIEW (X, N) AS\nselect id as x, n from parent where n <> 'a;b' -- tail\n/\n"
                + "COMMENT ON TABLE PLAIN_VIEW IS 'view''s; -- c';\nCOMMENT ON COLUMN PLAIN_VIEW.X IS 'the x';\n"
                + "CREATE OR REPLACE trigger tv instead of insert on plain_view begin null; end;\n/\nALTER TRIGGER TV DISABLE;\n"
                + "CREATE OR REPLACE trigger \"a last\" instead of insert on plain_view follows tv begin null; end;\n/\n"
                + "CREATE OR REPLACE trigger \"tv 2\" instead of delete on plain_view declare s varchar2(10) := 'a;b'; begin null; end;\n/\n", view);
        }

        // Oracle can't replace one, so the script runs as its comment says.
        [Fact]
        public async Task A_materialized_view_is_made_again_after_its_drop()
        {
            await using var source = await ConnectAsync(Source);

            var script = await source.Scripts.GetViewDefinition(Source, "PLAIN_MV");

            Assert.StartsWith("-- Oracle can't replace a materialized view: in the same schema, drop it first.\n-- DROP MATERIALIZED VIEW PLAIN_MV;\n"
                + "CREATE MATERIALIZED VIEW \"PLAIN_MV\" (\"ID\", \"N\")", script);
            Assert.Contains("AS select id, n from parent;\nCREATE INDEX \"IX_MV\" ON \"PLAIN_MV\" (\"N\");\n", script);
            Assert.DoesNotContain("TABLESPACE", script);
            Assert.DoesNotContain("STORAGE", script);
            await RunAsync(Source, script.Replace("\n-- DROP ", "\nDROP "));
            Assert.Equal(script, await source.Scripts.GetViewDefinition(Source, "PLAIN_MV"));
        }

        // For this kind Oracle makes an index of its own, which the script must leave to it.
        [Fact]
        public async Task A_materialized_view_with_an_index_of_Oracles()
        {
            await using var source = await ConnectAsync(Source);

            var script = await source.Scripts.GetViewDefinition(Source, "ROWID_MV");

            Assert.DoesNotContain("I_SNAP$_", script);
            await RunAsync(Source, script.Replace("\n-- DROP ", "\nDROP "));
            Assert.Equal(2, await _fixture.ScalarAsync($"select count(*) from dba_indexes where owner = '{Source}' and table_name = 'ROWID_MV'"));
        }

        // The schema's name in front of a dot is taken out, and here a table has that name too.
        [Fact]
        public async Task A_table_named_like_the_schema_keeps_a_script_that_runs()
        {
            await using var source = await ConnectAsync(Source);

            var script = await source.Scripts.GetCreateTableScript(Source, Source);

            await RunAsync(Source, $"drop table {Source};\n{script}");
            Assert.Equal(script, await source.Scripts.GetCreateTableScript(Source, Source));
        }

        [Fact]
        public async Task An_insert_and_the_first_rows()
        {
            await using var source = await ConnectAsync(Source);

            foreach (var table in new[] { "CHILD", "ONLY_ID", "ALL_TYPES" })
            {
                Assert.Equal(1, (await RunAsync(Source, await source.Scripts.GetInsertTableScript(Source, table))).Statements);
                Assert.Equal((1, 1), await RunAsync(Source, source.Scripts.GetTopNTableRecordsScript(Source, table, 100)));
            }
        }

        [Fact]
        public async Task The_templates_run_as_they_are()
        {
            await using var target = await ConnectAsync(Target);
            var scripts = (IPackageScriptGenerator)target.Scripts;

            foreach (var (script, statements) in new[]
            {
                (scripts.GetCreateNewTableScript(Target), 1), (scripts.GetCreateStoredProcedureScript(Target), 1), (scripts.GetCreateFunctionScript(Target), 1),
                (scripts.GetCreateViewScript(Target), 1), (scripts.GetCreatePackageScript(Target), 2)
            })
            {
                Assert.Equal(statements, (await RunAsync(Target, script)).Statements);
            }
            Assert.Equal((4, 2), await RunAsync(Target, """
                declare s varchar2(20); begin my_procedure(7, s); my_package.my_procedure(8); end;
                /
                select my_function(5), my_package.my_function(6) from dual;
                select * from my_view;
                insert into my_table values (default);
                """));

            foreach (var script in new[]
            {
                scripts.GetDropTableScript(Target, "MY_TABLE"), await scripts.GetDropViewScript(Target, "MY_VIEW", default), scripts.GetDropPackageScript(Target, "MY_PACKAGE"),
                await scripts.GetDropProcedureScript(Target, "MY_PROCEDURE"), await scripts.GetDropProcedureScript(Target, "MY_FUNCTION")
            })
            {
                Assert.Equal(1, (await RunAsync(Target, script)).Statements);
            }
            Assert.Equal(0, await _fixture.ScalarAsync($"select count(*) from dba_objects where owner = '{Target}' and object_name like 'MY\\_%' escape '\\'"));
        }

        [Fact]
        public async Task A_user_who_may_not_see_a_definition_is_told_what_is_missing()
        {
            await RunAsync(Source, $"grant select on parent to {Reader}; grant select on plain_view to {Reader}; grant select on plain_mv to {Reader}; grant execute on both to {Reader};");
            await using var reader = await ConnectAsync(Reader, Source);
            var scripts = (IPackageScriptGenerator)reader.Scripts;
            const string needsRole = "is not shown: another user's is given only to users with the role SELECT_CATALOG_ROLE.\n";

            Assert.Equal($"-- The definition of the table PARENT {needsRole}", await scripts.GetCreateTableScript(Source, "PARENT"));
            Assert.Equal($"-- The definition of the materialized view PLAIN_MV {needsRole}", await scripts.GetViewDefinition(Source, "PLAIN_MV"));
            Assert.Equal("DROP MATERIALIZED VIEW PLAIN_MV;", await scripts.GetDropViewScript(Source, "PLAIN_MV", default));
            Assert.Equal("-- Without a body: if this package has one, only a user with the DEBUG privilege on the package can see it.\n"
                + "CREATE OR REPLACE package both as procedure p; end both;\n/\n", await scripts.GetPackageDefinition(Source, "BOTH"));
            Assert.StartsWith("-- The view has more than this script makes, and Oracle drops it when the view is replaced: triggers TV, \"a last\", \"tv 2\".\nCREATE OR REPLACE VIEW PLAIN_VIEW (X, N) AS\n",
                await scripts.GetViewDefinition(Source, "PLAIN_VIEW"));
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => scripts.GetProcedureDefinition(Source, "PLAIN"));

        }

        // A division on a line of its own ends a statement here, so a run would send two halves.
        [Fact]
        public async Task A_text_the_app_cannot_split_runs_nothing()
        {
            await using var source = await ConnectAsync(Source);
            await RunAsync(Source, "begin execute immediate 'create procedure slashed is x number := 4' || chr(10) || '/' || chr(10) || '2; begin null; end;'; end;");

            var script = await source.Scripts.GetProcedureDefinition(Source, "SLASHED");

            Assert.Equal($"-- {OracleDefinitionScript.ReadOtherwise}\n-- CREATE OR REPLACE procedure slashed is x number := 4\n-- /\n-- 2; begin null; end;\n-- /\n", script);
            Assert.Equal(0, (await RunAsync(Source, script)).Statements);
        }

        // The list in OracleWords: every word that the server calls reserved, or reserved as an attribute's name.
        [Fact]
        public async Task The_reserved_words_get_quotes()
        {
            await using var client = await _fixture.OpenAsync(OracleServerFixture.SystemUser, OracleServerFixture.Password);
            var words = new List<string>();
            await foreach (var item in client.Queries.StreamQuery("select keyword from v$reserved_words where (reserved = 'Y' or res_attr = 'Y') and regexp_like(keyword, '^[A-Z]')", 1000))
            {
                if (item is QueryBatch batch)
                {
                    words.AddRange(batch.Rows.Select(row => row.First()!.ToString()!));
                }
            }

            Assert.NotEmpty(words);
            Assert.DoesNotContain(words, word => !OracleWords.NeedQuotes.Contains(word));
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleScriptRoundTripTestsOnFree : OracleScriptRoundTripTests
    {
        public OracleScriptRoundTripTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }

        // Only 23 has them. As an ordinary view its text would mean something else.
        [Fact]
        public async Task A_duality_view_stays_one()
        {
            await RunAsync(Source, "create json relational duality view dual_view as select json {'_id' : p.id, 'n' : p.n} from parent p with insert update delete;");
            await using var source = await ConnectAsync(Source);

            var script = await source.Scripts.GetViewDefinition(Source, "DUAL_VIEW");

            Assert.StartsWith("CREATE OR REPLACE FORCE EDITIONABLE JSON RELATIONAL DUALITY VIEW \"DUAL_VIEW\"", script);
            await RunAsync(Source, script);
            Assert.Equal(script, await source.Scripts.GetViewDefinition(Source, "DUAL_VIEW"));
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleScriptRoundTripTestsOnXe : OracleScriptRoundTripTests
    {
        public OracleScriptRoundTripTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
