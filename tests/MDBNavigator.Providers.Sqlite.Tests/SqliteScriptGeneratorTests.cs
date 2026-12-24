using MDBNavigator.Providers.Abstractions;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // The scripts of real files. They run the way the app runs them, cut by its splitter and one statement at a time, but on a
    // connection of the test's own: the provider opens files read-only.
    public sealed class SqliteScriptGeneratorTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();

        public void Dispose() => _files.Dispose();

        // ReplaceLineEndings: Git may write this file with \r\n.
        private static readonly string Objects = ("""
            create table if not exists main.parent /* p */ (id integer primary key autoincrement, "na me" text collate nocase default 'x;y' /* c; */ unique);
            create table child (id int primary key, pid integer constraint fk references parent on delete cascade, b default (1 -- one
                ), g as (id * 2) stored, check (b <> ';')) without rowid /* tail;
            """ + "\n*/;\n" + """
            create unique index if not exists main.ix_child on child(pid, lower(b)) where b > 0 -- tail
            ;
            create index "ix ""2" on CHILD(b desc);
            create temp table left_out (a);
            create trigger if not exists main.tr_child after insert on CHILD when new.id > 0 begin
                update child set b = case when b = ';' then 1 else 2 end; -- end;
                delete from child where id < 0;
            end -- tail
            ;
            create table typed (a int not null, b text) strict -- tail
            ;
            create table copied as select 1 as a, 'x' as "b c";
            create table "a""b.c;d'e[f]é漢" ("select" int, "x
            y" text);
            create table "trigger" (a);
            create view if not exists main.plain as select id, "na me" from main.parent -- tail; not over
            ;
            create view "with trigger"(x, y) as select 1, ';' /* tail */;
            create trigger tr_view instead of insert on "with trigger" begin select 1; end;
            create table renamed (a, b, c -- note
            );
            create index ix_renamed on renamed(a);
            alter table renamed rename to "new name";
            alter table "new name" add column d int not null default 5;
            alter table "new name" rename column a to "sel ect";
            alter table "new name" drop column b;
            alter table "new name" add constraint positive check (d > 0);
            create view broken as select * from nosuch;
            create trigger broken_too after insert on typed begin insert into nosuch values (1); end;
            """).ReplaceLineEndings("\n");

        private const string ChangedByEditor =
            "-- Shown as a comment: it has a special line break inside (such as a carriage return alone), which the editor would change. Then it could do something else.\n";

        // An index's text also keeps the white space that stood before its semicolon.
        private const string Catalog = """
            select type || '|' || name || '|' || lower(tbl_name) || '|' || rtrim(sql, ' ' || char(10, 13)) from sqlite_schema
            where name not like 'sqlite\_%' escape '\' and sql is not null order by type, name
            """;

        private static List<string> Read(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var values = new List<string>();
            while (reader.Read())
            {
                values.Add(reader.IsDBNull(0) ? "NULL" : reader.GetString(0));
            }
            return values;
        }

        private static void RunScript(SqliteConnection connection, string script)
        {
            // The editor makes all line breaks the same before anything runs.
            foreach (var statement in SqliteScriptSplitter.Split(SqliteDefinitionScriptTests.AsEditor(script)))
            {
                SqliteTestFiles.Run(connection, statement.Text);
            }
        }

        private Task<string> ScriptAsync(string database, Func<IScriptGenerator, string> script) => ScriptAsync(database, scripts => Task.FromResult(script(scripts)));

        private async Task<string> ScriptAsync(string database, Func<IScriptGenerator, Task<string>> script)
        {
            await using var client = SqliteClient.Open(_files.Open(), new SqliteWorkPlaces(new SqliteOptions()), database);
            return await script(client.Scripts);
        }

        private async Task<string> AllScriptsAsync(string database)
        {
            await using var client = SqliteClient.Open(_files.Open(), new SqliteWorkPlaces(new SqliteOptions()), database);
            var script = "";
            foreach (var table in (await client.Schema.GetTables()).Where(table => !table.Name.StartsWith("sqlite_")))
            {
                script += await client.Scripts.GetCreateTableScript("main", table.Name);
            }
            foreach (var view in await client.Schema.GetViews())
            {
                script += await client.Scripts.GetViewDefinition("main", view.Name);
            }
            return script;
        }

        [Fact]
        public async Task The_definitions_make_the_same_objects_again()
        {
            _files.Create("a.db", Objects);
            using var target = SqliteTestFiles.Connect(_files["b.db"]);

            RunScript(target, await AllScriptsAsync("a.db"));

            using var source = SqliteTestFiles.Connect(_files["a.db"]);
            var expected = Read(source, Catalog);
            Assert.Equal(16, expected.Count);
            Assert.Equal(expected, Read(target, Catalog));
        }

        [Fact]
        public async Task A_views_script_runs_where_it_came_from()
        {
            _files.Create("a.db", "create view v as select 1 as a; create trigger r instead of insert on V begin select 1; end;");
            var script = await ScriptAsync("a.db", scripts => scripts.GetViewDefinition("main", "v"));
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            var before = Read(connection, Catalog);

            RunScript(connection, script);
            Assert.Equal(before, Read(connection, Catalog));

            RunScript(connection, script.Replace("select 1 as a", "select 2 as a"));
            Assert.Equal(["2"], Read(connection, "select a from v"));
            Assert.Equal(["r"], Read(connection, "select name from sqlite_schema where type = 'trigger'"));
        }

        // The app closes the run's connection after an error, which undoes the open transaction.
        [Fact]
        public async Task A_view_stays_when_the_new_one_fails()
        {
            _files.Create("a.db", "create view v as select 1 as a; create trigger r instead of insert on v begin select 1; end;");
            var script = await ScriptAsync("a.db", scripts => scripts.GetViewDefinition("main", "v"));
            using (var connection = SqliteTestFiles.Connect(_files["a.db"]))
            {
                Assert.Throws<SqliteException>(() => RunScript(connection, script.Replace("select 1 as a", "select from")));
            }

            using var after = SqliteTestFiles.Connect(_files["a.db"]);
            Assert.Equal(["v", "r"], Read(after, "select name from sqlite_schema"));
        }

        // As the script's comment says.
        [Fact]
        public async Task A_view_with_another_name_leaves_the_old_one_alone()
        {
            _files.Create("a.db", "create view v as select 1 as a; create trigger r instead of insert on v begin select 1; end;");
            var script = await ScriptAsync("a.db", scripts => scripts.GetViewDefinition("main", "v"));
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);

            Assert.Contains("\n-- Then also give every trigger a new name, and put the new view's name after its ON.\n", script);
            RunScript(connection, script.Replace("DROP VIEW IF EXISTS \"v\";\n", "").Replace("VIEW v ", "VIEW w ").Replace("TRIGGER r ", "TRIGGER s ").Replace(" on v ", " on w "));

            Assert.Equal(["v|v", "r|v", "w|w", "s|w"], Read(connection, "select name || '|' || tbl_name from sqlite_schema"));
        }

        [Fact]
        public async Task The_templates_run_as_they_are()
        {
            _files.Create("a.db", "create table t(a);");
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);

            var table = await ScriptAsync("a.db", scripts => scripts.GetCreateNewTableScript("main"));
            Assert.Equal("CREATE TABLE \"MyTable\"\n(\n    \"Id\" integer PRIMARY KEY\n);", table);
            RunScript(connection, table);
            var view = await ScriptAsync("a.db", scripts => scripts.GetCreateViewScript("main"));
            Assert.Equal("CREATE VIEW \"MyView\" AS\nSELECT 1 AS \"Id\", 'your query here' AS \"Name\";", view);
            RunScript(connection, view);

            RunScript(connection, await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "MyTable")));
            Assert.Equal(["1"], Read(connection, "select Id from MyTable"));
            Assert.Equal(["your query here"], Read(connection, "select Name from MyView"));
            RunScript(connection, await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "MyTable")));
            RunScript(connection, await ScriptAsync("a.db", scripts => scripts.GetDropViewScript("main", "MyView")));
            Assert.Equal(["t"], Read(connection, "select name from sqlite_schema"));
        }

        // The row is what INSERT ... DEFAULT VALUES makes.
        [Fact]
        public async Task An_insert_has_every_columns_default()
        {
            _files.Create("a.db", """
                create table t (id integer primary key, n not null default 1, "a b" default abc, c default "it's", d default [x y], e default (1 -- one
                    ), f default (2 + 3), g as (n + 1), h as (n + 2) stored, i default -1.5, j default true, k, l default current_date, m default ('a' || 'b'), o default x'00ff');
                """.ReplaceLineEndings("\n"));

            var script = await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "t"));

            Assert.Equal("INSERT INTO \"t\" (\"id\", \"n\", \"a b\", \"c\", \"d\", \"e\", \"f\", \"i\", \"j\", \"k\", \"l\", \"m\", \"o\")\n"
                + "VALUES (NULL, 1, 'abc', 'it''s', 'x y', 1 -- one\n, 2 + 3, -1.5, true, NULL, current_date, 'a' || 'b', x'00ff');", script);
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            RunScript(connection, script + "insert into t default values;");
            const string row = "select quote(n) || quote(\"a b\") || quote(c) || quote(d) || quote(e) || quote(f) || quote(g) || quote(h) || quote(i) || quote(j) || quote(k) || quote(l) || quote(m) || quote(o) from t where id = ";
            Assert.Equal(Read(connection, row + 2), Read(connection, row + 1));
        }

        [Fact]
        public async Task An_insert_asks_for_a_key_that_SQLite_does_not_number()
        {
            _files.Create("a.db", """
                create table number (id integer primary key, a unique);
                create table "in""t" ("i
                d" int primary key, a);
                create table backwards (id integer primary key desc);
                create table two (a, b not null, c default 1, d, primary key (a, b, c, d));
                create table rowless (id int primary key) without rowid;
                """.ReplaceLineEndings("\n"));
            const string asks = "-- Put a value in: {0}. SQLite doesn't number this primary key, and would keep the NULL.\nINSERT INTO ";

            Assert.StartsWith("INSERT", await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "number")));
            Assert.StartsWith(string.Format(asks, "\"i d\""), await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "in\"t")));
            Assert.StartsWith(string.Format(asks, "\"a\", \"d\""), await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "two")));
            // SQLite refuses the NULL there itself.
            Assert.StartsWith("INSERT", await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "rowless")));

            var script = await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "backwards"));
            Assert.StartsWith(string.Format(asks, "\"id\""), script);
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            RunScript(connection, script + script);
            Assert.Equal(["2"], Read(connection, "select count(*) || '' from backwards where id is null"));
        }

        // A view and a trigger with \r\n only: the script is of one kind, runs as it is and makes the same texts.
        [Fact]
        public async Task A_view_with_crlf_is_made_again_as_it_was()
        {
            _files.Create("a.db", "create view v as\r\nselect 'x\r\ny' as a;\r\ncreate trigger r instead of insert on v begin\r\n select 1;\r\n end;");
            var script = await ScriptAsync("a.db", scripts => scripts.GetViewDefinition("main", "v"));
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            var before = Read(connection, "select sql from sqlite_schema order by name");

            Assert.Equal(script, SqliteDefinitionScriptTests.AsEditor(script));
            RunScript(connection, script);

            Assert.Equal(before, Read(connection, "select sql from sqlite_schema order by name"));
            Assert.Equal(["x\r\ny"], Read(connection, "select a from v"));
        }

        // The bytes of a text need not be UTF-8. Only writing the catalog by hand makes one here: x'ff' in a literal.
        [Fact]
        public async Task A_text_that_is_not_utf8_is_a_comment()
        {
            const string view = "CREATE VIEW v as select '";
            const string table = "CREATE TABLE t(a default '";
            _files.Create("a.db", "create view v as select 1; create table t(a); pragma writable_schema = on;"
                + $"update sqlite_schema set sql = cast(x'{Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes(view))}ff27' as text) where name = 'v';"
                + $"update sqlite_schema set sql = cast(x'{Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes(table))}ff2729' as text) where name = 't';");
            const string reason = "-- Shown as a comment: it has characters the app can't read.\n-- ";

            Assert.StartsWith(reason + "CREATE VIEW", await ScriptAsync("a.db", scripts => scripts.GetViewDefinition("main", "v")));
            Assert.StartsWith(reason + "CREATE TABLE", await ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "t")));
            Assert.StartsWith(reason + "INSERT", await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "t")));
        }

        // "b" points to a column that is computed from one that is set to NULL.
        [Fact]
        public async Task A_drop_names_the_tables_that_follow_a_generated_column()
        {
            _files.Create("a.db", """
                create table p (id integer primary key);
                create table a (code references p on delete set null, g as (coalesce(code, 0)) stored unique);
                create table b (x references a(g) on update cascade);
                insert into p values (1); insert into a values (1); insert into b values (1);
                """.ReplaceLineEndings("\n"));

            var script = await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "p"));

            Assert.Equal("-- This also changes rows in: \"a\", \"b\" (foreign keys with SET NULL, SET DEFAULT or ON UPDATE CASCADE).\nDROP TABLE \"p\";", script);
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            RunScript(connection, script);
            Assert.Equal(["0"], Read(connection, "select x || '' from b"));
        }

        // Only a file changed by hand has an index with an empty text (SQLite reads it like its own, which have none).
        [Fact]
        public async Task An_empty_text_is_left_out()
        {
            _files.Create("a.db", "create table t(a unique); pragma writable_schema = on; update sqlite_schema set sql = '' where type = 'index';");

            Assert.Equal("CREATE TABLE t(a unique);\n", await ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "t")));
        }

        // For SQLite all of it up to the \n is a comment. The editor makes a line break of the \r.
        [Fact]
        public async Task A_default_that_hides_a_statement_is_a_comment()
        {
            _files.Create("a.db", "create table keep(a); create table t(a int default (1 -- one\r, 2); drop table keep; --\n), b);");

            var script = await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "t"));

            Assert.StartsWith(ChangedByEditor + "-- INSERT INTO \"t\"", script);
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            RunScript(connection, script);
            Assert.Equal(["keep", "t"], Read(connection, "select name from sqlite_schema"));
        }

        [Fact]
        public async Task A_definition_that_the_editor_would_change_is_a_comment()
        {
            _files.Create("a.db", "create table more(a -- one\r, b\n); create view v as select 1 as a where 0 -- none\r or 1\n;"
                + "create table t(a); create trigger r after insert on t begin select 1; -- a\r delete from t;\n end;");

            foreach (var table in new[] { "more", "t" })
            {
                Assert.StartsWith(ChangedByEditor + "-- CREATE TABLE ", await ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", table)));
            }
            Assert.StartsWith(ChangedByEditor + "-- CREATE VIEW ", await ScriptAsync("a.db", scripts => scripts.GetViewDefinition("main", "v")));
        }

        // In the editor both names would become "a\nb".
        [Theory]
        [InlineData("a\rb")]
        [InlineData("a\r\nb")]
        public async Task A_name_that_the_editor_would_change_is_a_comment(string name)
        {
            var quoted = SqliteIdentifier.Quote(name);
            _files.Create("a.db", $"create table {quoted}(a); create table \"a\nb\"(a); create view {SqliteIdentifier.Quote("v" + name)} as select 1; create view \"va\nb\" as select 1;"
                + $"create table \"column\"({quoted}); create table child(p references {quoted} on delete cascade);");
            var scripts = new[]
            {
                await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", name)),
                await ScriptAsync("a.db", scripts => scripts.GetDropViewScript("main", "v" + name)),
                await ScriptAsync("a.db", scripts => scripts.GetTopNTableRecordsScript("main", name, 100)),
                await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", name)),
                await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "column")),
                await ScriptAsync("a.db", scripts => scripts.GetViewDefinition("main", "v" + name))
            };

            // A view's script is written with \r\n when the file's line breaks all are, so that one runs.
            Assert.All(name.Contains("\r\n") ? scripts[..^1] : scripts, script =>
            {
                Assert.Contains(ChangedByEditor, script);
                Assert.All(script.TrimEnd('\n').Split('\n', '\r'), line => Assert.StartsWith("-- ", line));
            });
        }

        [Theory]
        [InlineData("plain")]
        [InlineData("select")]
        [InlineData("a\"b")]
        [InlineData("x\"; drop table keep; --")]
        [InlineData("a.b [c] 'd' `e`")]
        [InlineData("é漢\n1")]
        public async Task Every_name_works(string name)
        {
            var quoted = SqliteIdentifier.Quote(name);
            _files.Create("a.db", $"create table {quoted} ({quoted} int); create table keep(a);");
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);

            RunScript(connection, await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", name)));
            Assert.Equal(["NULL"], Read(connection, await ScriptAsync("a.db", scripts => scripts.GetTopNTableRecordsScript("main", name, 100))));
            RunScript(connection, await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", name)));

            Assert.Equal(["keep"], Read(connection, "select name from sqlite_schema"));
        }

        [Fact]
        public async Task A_number_of_rows_below_zero_means_all()
        {
            _files.Create("a.db", "create table t(a);");

            Assert.Equal("SELECT * FROM \"t\" LIMIT 100;", await ScriptAsync("a.db", scripts => scripts.GetTopNTableRecordsScript("main", "t", 100)));
            Assert.Equal("SELECT * FROM \"t\";", await ScriptAsync("a.db", scripts => scripts.GetTopNTableRecordsScript("main", "t", -1)));
            Assert.Equal("SELECT * FROM \"t\";", await ScriptAsync("a.db", scripts => scripts.GetTopNTableRecordsScript("main", "t", null)));
        }

        // "far" is emptied only because "near" is.
        [Fact]
        public async Task A_drop_that_empties_other_tables_says_so()
        {
            _files.Create("a.db", """
                create table p (id integer primary key, up references p on delete cascade);
                create table near (id integer primary key, p references P on delete cascade, again references p on delete cascade);
                create table far (n references near(id) on delete cascade);
                create table "set
                null" (p references p on delete set null);
                create table fails (p references p);
                insert into p values (1, null); insert into near values (1, 1, 1); insert into far values (1); insert into "set
                null" values (1);
                """.ReplaceLineEndings("\n"));

            var script = await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "p"));

            Assert.Equal("-- This also deletes rows in: \"far\", \"near\" (foreign keys with ON DELETE CASCADE).\n"
                + "-- This also changes rows in: \"set null\" (foreign keys with SET NULL, SET DEFAULT or ON UPDATE CASCADE).\nDROP TABLE \"p\";", script);
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            RunScript(connection, script);
            Assert.Equal(["0"], Read(connection, "select (select count(*) from near) + (select count(*) from far) || ''"));
            Assert.Equal("DROP TABLE \"far\";", await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "far")));
        }

        // The keys follow a column, not a table: "apart" points to the id of "a", which stays.
        [Fact]
        public async Task A_drop_names_the_tables_that_follow_a_changed_key()
        {
            _files.Create("a.db", """
                create table p (id integer primary key);
                create table a (id integer primary key, code int unique default 7 references p on delete set default);
                create table b (code int primary key references A(CODE) on update cascade);
                create table c (x int references b on update set null, y int unique, foreign key (x) references b);
                create table apart (id int references a on update cascade, code int references a(code));
                insert into p values (1), (7); insert into a values (1, 1); insert into b values (1); insert into c values (1, 1);
                create trigger tc after update on C begin update apart set id = null; end;
                create trigger tp after delete on p begin delete from apart; end;
                """.ReplaceLineEndings("\n"));

            var script = await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "p"));

            Assert.Equal("-- This also changes rows in: \"a\", \"b\", \"c\" (foreign keys with SET NULL, SET DEFAULT or ON UPDATE CASCADE).\n"
                + "-- Triggers of these tables can run too, and change more.\nDROP TABLE \"p\";", script);
        }

        // What the warning is about, on SQLite's own behaviour. The dropped table's own trigger doesn't run.
        [Fact]
        public async Task A_drop_runs_the_triggers_and_updates_of_other_tables()
        {
            _files.Create("a.db", """
                create table p (id integer primary key);
                create table a (code int unique references p on delete set null);
                create table b (code int references a(code) on update cascade);
                create table gone (p references p on delete cascade);
                create table log (what);
                create trigger ta after update on a begin insert into log values ('a'); end;
                create trigger tb after update on b begin insert into log values ('b'); end;
                create trigger tg after delete on gone begin insert into log values ('gone'); end;
                create trigger tp after delete on p begin insert into log values ('p'); end;
                insert into p values (1); insert into a values (1); insert into b values (1); insert into gone values (1);
                """.ReplaceLineEndings("\n"));
            var script = await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "p"));
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);

            RunScript(connection, script);

            Assert.Equal(["a", "b", "gone"], Read(connection, "select what from log order by what"));
            Assert.Equal(["NULL"], Read(connection, "select code from b"));
            Assert.Equal("-- This also deletes rows in: \"gone\" (foreign keys with ON DELETE CASCADE).\n"
                + "-- This also changes rows in: \"a\", \"b\" (foreign keys with SET NULL, SET DEFAULT or ON UPDATE CASCADE).\n"
                + "-- Triggers of these tables can run too, and change more.\nDROP TABLE \"p\";", script);
        }

        // Preparing the DROP with foreign keys on compiles the child's trigger and all its views, each twice as large as the last one.
        [Fact]
        public async Task A_drop_script_does_not_compile_what_hangs_on_the_table()
        {
            _files.Create("a.db", "create table p(id integer primary key); create table c(p references p on delete cascade); create table t(id); create table log(x); create view v0 as select id as x from t;"
                + string.Concat(Enumerable.Range(1, 22).Select(i => $"create view v{i} as select x + x as x from v{i - 1};"))
                + "create trigger r after delete on c begin insert into log select x from v22; end;");
            await using var client = SqliteClient.Open(_files.Open(), new SqliteWorkPlaces(new SqliteOptions()), "a.db");
            raw.sqlite3_memory_highwater(1);

            var script = client.Scripts.GetDropTableScript("main", "p");

            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 20_000_000);
            Assert.EndsWith("\n-- Triggers of these tables can run too, and change more.\nDROP TABLE \"p\";", script);
        }

        [Fact]
        public void The_connection_has_its_foreign_keys_again_after_a_script()
        {
            _files.Create("a.db", "create virtual table f using fts5(a); create table p(id integer primary key);");
            using var connection = _files.Open().Open("a.db");
            var scripts = new SqliteScriptGenerator(connection);

            foreach (var table in new[] { "p", "f_data" })
            {
                scripts.GetDropTableScript("main", table);
                Assert.Equal(1L, SqliteTestFiles.Run(connection, "pragma foreign_keys;"));
            }
        }

        [Fact]
        public async Task A_drop_names_twenty_tables_at_most()
        {
            _files.Create("a.db", "create table p (id integer primary key);"
                + string.Concat(Enumerable.Range(10, 22).Select(n => $"create table c{n} (p references p on delete cascade);")));

            Assert.StartsWith($"-- This also deletes rows in: {string.Join(", ", Enumerable.Range(10, 20).Select(n => $"\"c{n}\""))} and 2 more (",
                await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "p")));
        }

        [Fact]
        public async Task What_SQLite_keeps_for_itself_is_a_comment()
        {
            _files.Create("a.db", "create virtual table f using fts5(a, b); create table f_notes(a); create table n(id integer primary key autoincrement); insert into n values (1); analyze;");

            Assert.Equal("-- This app doesn't make virtual tables: run this with another program.\nCREATE VIRTUAL TABLE f using fts5(a, b);\n",
                await ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "f")));
            Assert.Equal("INSERT INTO \"f\" (\"a\", \"b\")\nVALUES (NULL, NULL);", await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "f")));
            Assert.Equal("DROP TABLE \"f\";", await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "f")));

            const string made = "-- SQLite makes this table itself, and refuses this statement.\n-- CREATE TABLE ";
            Assert.Equal(made + "'f_data'(id INTEGER PRIMARY KEY, block BLOB);\n", await ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "f_data")));
            Assert.Equal(made + "sqlite_sequence(name,seq);\n", await ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "sqlite_sequence")));
            Assert.Equal(made + "sqlite_stat1(tbl,idx,stat);\n", await ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "sqlite_stat1")));
            Assert.Equal("CREATE TABLE f_notes(a);\n", await ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "f_notes")));

            Assert.Equal("-- SQLite refuses this: only the virtual table that this table belongs to may change it.\n-- INSERT INTO \"f_data\" (\"id\", \"block\")\n-- VALUES (NULL, NULL);\n",
                await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "f_data")));
            Assert.Equal("INSERT INTO \"sqlite_sequence\" (\"name\", \"seq\")\nVALUES (NULL, NULL);", await ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", "sqlite_sequence")));

            Assert.Equal("-- SQLite refuses this: table f_data may not be dropped.\n-- DROP TABLE \"f_data\";\n", await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "f_data")));
            Assert.Equal("-- SQLite refuses this: table sqlite_sequence may not be dropped.\n-- DROP TABLE \"sqlite_sequence\";\n",
                await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "sqlite_sequence")));
            Assert.Equal("DROP TABLE \"sqlite_stat1\";", await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "sqlite_stat1")));
        }

        // As SpatiaLite's files have them. Nothing can be asked about such a table, but the other tables' scripts must not fail because of it.
        [Fact]
        public async Task A_virtual_table_of_an_unknown_module()
        {
            _files.Create("a.db", "create table p(id integer primary key); create table c(p references p on delete cascade); pragma writable_schema = on;"
                + "insert into sqlite_schema values ('table', 'geo', 'geo', 0, 'CREATE VIRTUAL TABLE geo USING nosuchmodule(x)');");

            Assert.EndsWith("CREATE VIRTUAL TABLE geo USING nosuchmodule(x);\n", await ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "geo")));
            Assert.Equal("-- SQLite refuses this: no such module: nosuchmodule.\n-- DROP TABLE \"geo\";\n", await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "geo")));
            Assert.Contains("rows in: \"c\"", await ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "p")));
        }

        // Only a file changed by hand has one: SQLite's own index, listed as a table.
        [Fact]
        public async Task A_table_without_a_text_is_not_found()
        {
            _files.Create("a.db", "create table t(a unique); pragma writable_schema = on; update sqlite_schema set type = 'table' where name = 'sqlite_autoindex_t_1';");

            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "sqlite_autoindex_t_1")));
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", "sqlite_autoindex_t_1")));
            Assert.Equal("CREATE TABLE t(a unique);\n", await ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "t")));
        }

        [Fact]
        public async Task An_object_that_is_not_there_is_not_found()
        {
            _files.Create("a.db", "create table t(a); create view v as select 1; create index i on t(a);");

            foreach (var name in new[] { "nosuch", "i", "T" })
            {
                await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", name)));
                await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ScriptAsync("a.db", scripts => scripts.GetInsertTableScript("main", name)));
                await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ScriptAsync("a.db", scripts => scripts.GetDropTableScript("main", name)));
                await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ScriptAsync("a.db", scripts => scripts.GetViewDefinition("main", name)));
            }
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ScriptAsync("a.db", scripts => scripts.GetCreateTableScript("main", "v")));
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ScriptAsync("a.db", scripts => scripts.GetViewDefinition("main", "t")));
        }

        [Fact]
        public async Task Another_schema_and_an_empty_name_are_refused_and_routines_are_not_available()
        {
            _files.Create("a.db", "create table t(a);");

            await Assert.ThrowsAsync<ArgumentException>(() => ScriptAsync("a.db", scripts => scripts.GetTopNTableRecordsScript("a.db", "t", 1)));
            await Assert.ThrowsAsync<ArgumentException>(() => ScriptAsync("a.db", scripts => scripts.GetCreateNewTableScript("temp")));
            await Assert.ThrowsAsync<ArgumentException>(() => ScriptAsync("a.db", scripts => scripts.GetDropViewScript("main", " ")));
            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => ScriptAsync("a.db", scripts => scripts.GetCreateFunctionScript("main")));
            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => ScriptAsync("a.db", scripts => scripts.GetProcedureDefinition("main", "t")));
        }
    }
}
