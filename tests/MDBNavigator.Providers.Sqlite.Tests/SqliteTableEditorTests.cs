using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Abstractions.TableData;
using SQLitePCL;
using System.Diagnostics;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // Rows, the review script and Apply, with real files.
    public sealed class SqliteTableEditorTests : IDisposable
    {
        private const string Setup = """
            create table t(id integer primary key, n int, r real, s text collate nocase, x, b blob, g as (n * 2));
            insert into t values (1, 5, 1.5, 'Abc', 5, x'00ff'), (2, null, 5, '', '5', null), (3, 'text', 1e300, 'it''s', 5.0, 'text'), (4, 9007199254740993, -0.1, cast(x'61e9' as text), null, x'');
            create table k(a text collate nocase, b, v, primary key (a, b)) without rowid;
            insert into k values ('x', 1, 1), ('x', '1', 2), ('x', x'31', 3), ('y', 1.5, 4);
            create table nokey(a); insert into nokey values (2), (1);
            create table nullkey(k text primary key, v); insert into nullkey values (null, 1), ('a', 2);
            create table strange(rowid text primary key, _rowid_, oid); insert into strange values ('a', 1, 2);
            create table "odd ""name"" é"("a b" integer primary key, "select" text);
            create view v as select * from t;
            create virtual table f using fts5(a);
            create table rule(id integer primary key, u unique on conflict replace, n not null on conflict ignore); insert into rule values (1, 'a', 1), (2, 'b', 1);
            create table parent(id integer primary key, name); create table child(id integer primary key, p references parent(id) on delete cascade, q references parent(id) deferrable initially deferred);
            insert into parent values (1, 'a'), (2, 'b'); insert into child values (1, 1, null), (2, 1, null), (3, null, 2);
            create table lost(id integer primary key, v); create table lostkey(id integer primary key, p references nokey(a)); create table lostfunction(id integer primary key, v);
            create trigger lost_d after delete on lost begin insert into nosuch values (1); end;
            create trigger lost_f after delete on lostfunction begin select nosuch(old.id); end;
            create table lostparent(id integer primary key, v); create table lostchild(p references lostparent(v));
            create table log(x); create table tr(id integer primary key, v);
            create trigger tr_i before insert on tr when new.v = 'no' begin select raise(ignore); end;
            create trigger tr_r before insert on tr when new.v = 'back' begin select raise(rollback, 'not this one'); end;
            create trigger tr_l after insert on tr begin insert into log values (new.v), (new.v); end;
            """;

        private readonly SqliteTestFiles _files = new();
        private readonly SqliteWorkPlaces _places = new(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 0 };

        public SqliteTableEditorTests()
        {
            _files.Create("a.db", Setup);
        }

        public void Dispose()
        {
            foreach (var file in new DirectoryInfo(_files.Folder).EnumerateFiles())
            {
                file.IsReadOnly = false;
            }
            _files.Dispose();
        }

        private SqliteTableEditor Editor(TimeSpan? timeout = null, string database = "a.db")
            => new(_files.Open(allowWrites: true), _places, database) { Timeout = timeout ?? SqliteTableEditor.UsualTimeout };

        private Task<TableRows> LoadAsync(string table, string? filter = null, int maxRows = 100, int maxChars = 100) => Editor().GetRows("main", table, filter, maxRows, maxChars);

        private static string?[][] Values(TableRows rows) => rows.Rows.Select(row => row.Values.ToArray()).ToArray();

        private string Dump(string sql, string database = "a.db")
        {
            using var connection = SqliteTestFiles.Connect(_files[database]);
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read())
            {
                rows.Add(string.Join(" ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetValue(i))));
            }
            return string.Join("|", rows);
        }

        private static TableChange Update(string[] key, params (string Column, string? Value, string? Original)[] cells)
            => new() { Kind = TableChangeKind.Update, Key = key, Cells = cells.Select(cell => new CellChange { Column = cell.Column, Value = cell.Value, Original = cell.Original }).ToList() };
        private static TableChange Delete(params string[] key) => new() { Kind = TableChangeKind.Delete, Key = key, Cells = [] };
        private static TableChange Insert(params (string Column, string? Value)[] cells)
            => new() { Kind = TableChangeKind.Insert, Cells = cells.Select(cell => new CellChange { Column = cell.Column, Value = cell.Value }).ToList() };

        [Fact]
        public async Task Each_value_shows_its_type_where_the_column_does_not()
        {
            var data = await LoadAsync("t");
            Assert.Equal(
            [
                ["1", "5", "1.5", "Abc", "5", "x'00FF'", "10"],
                ["2", null, "5.0", "", "'5'", null, null],
                ["3", "text", "1E+300", "it's", "5.0", "text", "0"],
                ["4", "9007199254740993", "-0.1", "CAST(x'61E9' AS TEXT)", null, "x''", "18014398509481986"]
            ], Values(data));
            Assert.True(data.HasPrimaryKey);
            Assert.False(data.HasMore);
            Assert.Equal(["integer", "int", "real", "text", "no type", "blob", "no type"], data.Columns.Select(column => column.DataTypeName.ToLowerInvariant()));
            Assert.Equal((1, false, true), (data.Columns[0].KeyPosition, data.Columns[0].IsNullable, data.Columns[0].HasDefault));
            Assert.Equal(ColumnReadOnlyReason.Generated, data.Columns[6].ReadOnly);
            Assert.All(data.Columns.Take(6), column => Assert.Null(column.ReadOnly));
            Assert.Equal(DbTypeCategory.Number, data.Columns[2].Category);
        }

        [Theory]
        [InlineData("nokey", null)]
        [InlineData("f", SqliteEditTable.VirtualTable)]
        [InlineData("f_data", SqliteEditTable.InnerTable)]
        [InlineData("nullkey", SqliteTableEditor.UnclearKey)]
        public async Task Rows_that_can_not_be_told_apart_are_read_only(string table, string? reason)
        {
            var data = await LoadAsync(table);
            Assert.False(data.HasPrimaryKey);
            Assert.Equal(reason, data.ReadOnlyReason);
        }

        // Something that hangs on the table doesn't work. Its rows can be read all the same, and the change says what is wrong.
        [Theory]
        [InlineData("lost", "no such table: main.nosuch")]
        [InlineData("lostfunction", "no such function: nosuch")]
        [InlineData("lostparent", "foreign key mismatch - \"lostchild\" referencing \"lostparent\"")]
        public async Task A_broken_trigger_or_key_does_not_hide_the_rows(string table, string message)
        {
            Assert.Equal(1, await Editor().Apply("main", table, [Insert(("id", "1"))]));
            var data = await LoadAsync(table);
            Assert.Equal((1, true), (data.Rows.Count, data.HasPrimaryKey));
            Assert.Equal(message, (await Assert.ThrowsAsync<TableChangeFailedException>(() => Editor().Apply("main", table, [Delete("1")]))).Message);
        }

        // Each view reads the one before twice, so compiling the trigger, or the DELETE of the child's rows, would take gigabytes.
        [Fact]
        public async Task What_hangs_on_a_table_is_not_compiled_to_show_its_rows()
        {
            var views = "create view v0 as select 1 as x; " + string.Concat(Enumerable.Range(1, 26).Select(i => $"create view v{i} as select a.x + b.x as x from v{i - 1} a, v{i - 1} b; "));
            _files.Create("nested.db", views + """
                create table t(id integer primary key); insert into t values (1);
                create trigger d after delete on t begin select x from v26; end;
                create table parent(id integer primary key); insert into parent values (1); create table child(p references parent(id) on delete cascade);
                create trigger c after delete on child begin select x from v26; end;
                """);
            foreach (var table in new[] { "t", "parent" })
            {
                // SqliteWorkPlaces' last limit is 768 MB here: compiled, this would fail.
                Assert.True((await Editor(database: "nested.db").GetRows("main", table, null, 10, 10)).HasPrimaryKey);
            }
        }

        [Fact]
        public async Task A_filter_can_leave_the_row_without_a_key_out()
        {
            Assert.True((await LoadAsync("nullkey", "k is not null")).HasPrimaryKey);
            // The columns may have the names of the row's number.
            Assert.Equal([["a", "1", "2"]], Values(await LoadAsync("strange")));
            Assert.Equal([["2"], ["1"]], Values(await LoadAsync("nokey")));
            var cut = await LoadAsync("k", "a = 'y'", maxChars: 2);
            Assert.Equal((SqliteTableEditor.UnclearKey, 1), (cut.ReadOnlyReason, cut.Rows[0].Cut!.Single()));
        }

        [Theory]
        [InlineData("main", "v")]
        [InlineData("main", "T")]
        [InlineData("other", "t")]
        [InlineData("main", "nosuch")]
        [InlineData("main", "sqlite_schema")]
        public async Task Only_tables_by_their_exact_name(string schema, string table)
            => await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => Editor().GetRows(schema, table, null, 10, 100));

        [Theory]
        [InlineData("id > 1 and s <> '' -- end", "3 4")]
        [InlineData("x = '5'", "2")]
        [InlineData("id in (select max(id) from t)", "4")]
        public async Task A_filter_is_a_condition_of_the_users_own(string filter, string ids)
            => Assert.Equal(ids, string.Join(' ', (await LoadAsync("t", filter)).Rows.Select(row => row.Values[0])));

        [Theory]
        [InlineData("1 = 1; drop table t", SqliteFilter.SemicolonMessage)]
        [InlineData("id = ?", SqliteFilter.ParameterMessage)]
        [InlineData("id = :id", SqliteFilter.ParameterMessage)]
        public async Task Another_kind_of_filter_is_refused(string filter, string message)
            => Assert.Equal(message, (await Assert.ThrowsAsync<InvalidScriptException>(() => LoadAsync("t", filter))).Message);

        [Fact]
        public async Task A_filter_has_the_limits_of_a_query()
        {
            var error = await Assert.ThrowsAsync<SqliteFileException>(() => LoadAsync("t", "nosuch = 1"));
            Assert.Equal("no such column: nosuch", error.Message);
            var clock = Stopwatch.StartNew();
            var late = await Assert.ThrowsAsync<InvalidScriptException>(() => Editor(TimeSpan.FromMilliseconds(300))
                .GetRows("main", "t", "(with recursive r(x) as (select 1 union all select x + 1 from r) select count(*) from r) > 0", 10, 100));
            Assert.Equal(SqliteTableEditor.LoadTookTooLong, late.Message);
            Assert.InRange(clock.Elapsed.TotalSeconds, 0.2, 5);
            using var stop = new CancellationTokenSource(200);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Editor()
                .GetRows("main", "t", "(with recursive r(x) as (select 1 union all select x + 1 from r) select count(*) from r) > 0", 10, 100, stop.Token));
        }

        [Fact]
        public async Task Rows_and_values_are_cut()
        {
            _files.Create("big.db", "create table t(id integer primary key, s, b); insert into t values (1, printf('%.5000c', 'é'), zeroblob(5000)), (2, printf('%.10c', 'é'), x'0102030405'), (3, 1, 1)");
            var data = await Editor(database: "big.db").GetRows("main", "t", null, 2, 10);
            Assert.True(data.HasMore);
            Assert.Equal([["1", new string('é', 10), "x'00000000"], ["2", new string('é', 10), "x'01020304"]], Values(data));
            Assert.Equal([1, 2], data.Rows[0].Cut!);
            Assert.Equal([2], data.Rows[1].Cut!);
            Assert.True(data.HasPrimaryKey);
        }

        [Fact]
        public async Task A_file_the_apps_user_may_not_write_shows_its_rows()
        {
            new FileInfo(_files["a.db"]).IsReadOnly = true;
            var data = await LoadAsync("t");
            Assert.Equal((4, false, SqliteTableEditor.NotWritable), (data.Rows.Count, data.HasPrimaryKey, data.ReadOnlyReason));
            Assert.Equal(SqliteTableEditor.NotWritable, (await Assert.ThrowsAsync<InvalidScriptException>(() => Editor().Apply("main", "t", [Delete("1")]))).Message);
        }

        [Fact]
        public async Task A_read_only_server_edits_nothing()
        {
            var editor = new SqliteTableEditor(_files.Open(), new SqliteWorkPlaces(new SqliteOptions()), "a.db");
            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => editor.GetRows("main", "t", null, 1, 1));
            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => editor.BuildScript("main", "t", []));
            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => editor.Apply("main", "t", []));
        }

        // Each change is made twice, on two copies of the file: by Apply, and by the review script in the app's own Run.
        [Fact]
        public async Task Apply_and_the_script_do_the_same()
        {
            (string Table, TableChange[] Changes)[] cases =
            [
                ("t", [Update(["1"], ("n", "text", "5"), ("r", "2", "1.5"), ("s", "aBC", "Abc"), ("x", "'5'", "5"), ("b", "x'01'", "x'00FF'")), Update(["2"], ("x", "5.0", "'5'"), ("n", "1e3", null)),
                    Update(["3"], ("x", null, "5.0"), ("s", "a\r\n;'\u2028--b", "it's"), ("b", "x''", "text")), Update(["4"], ("s", "CAST(x'E9E9' AS TEXT)", "CAST(x'61E9' AS TEXT)"), ("n", "9007199254740995", "9007199254740993")),
                    Insert(("s", "new")), Insert(), Insert(("id", "77"), ("x", "a\0b"), ("r", "9e999"))]),
                ("t", [Delete("1"), Insert(("id", "1"), ("x", "again")), Update(["2"], ("id", "20", "2"))]),
                ("k", [Update(["x", "1"], ("v", "one", "1")), Update(["x", "'1'"], ("v", "two", "2")), Delete("x", "x'31'"), Update(["y", "1.5"], ("a", "Y", "y"))]),
                ("strange", [Update(["a"], ("_rowid_", "9", "1"), ("rowid", "b", "a"))]),
                ("odd \"name\" é", [Insert(("a b", "1"), ("select", "x"))]),
                ("parent", [Delete("1")]),
                ("tr", [Insert(("v", "yes"))]),
            ];
            foreach (var (table, changes) in cases)
            {
                foreach (var name in new[] { "one.db", "two.db" })
                {
                    File.Copy(_files["a.db"], _files[name], overwrite: true);
                }
                Assert.Equal(changes.Length, await Editor(database: "one.db").Apply("main", table, changes));
                var script = await Editor(database: "two.db").BuildScript("main", table, changes);
                await foreach (var _ in new SqliteQueryRunner(_files.Open(allowWrites: true), _places, "two.db").StreamQuery(script, 100))
                {
                }
                foreach (var each in new[] { table, "child", "log" })
                {
                    var quoted = SqliteIdentifier.Quote(each);
                    var columns = Dump($"select group_concat('quote(' || '\"' || replace(name, '\"', '\"\"') || '\") || typeof(\"' || replace(name, '\"', '\"\"') || '\")', ', ') from pragma_table_xinfo('{each.Replace("'", "''")}')");
                    var after = Dump($"select {columns} from {quoted}", "one.db");
                    Assert.Equal(after, Dump($"select {columns} from {quoted}", "two.db"));
                    if (each == table)
                    {
                        Assert.NotEqual(after, Dump($"select {columns} from {quoted}"));
                    }
                }
            }
        }

        [Fact]
        public async Task The_script_as_it_is_shown()
        {
            Assert.Equal("""
                -- 3 change(s) to "k". Apply runs them in one transaction.
                -- Apply also undoes everything when an UPDATE or a DELETE finds no row, because the row was changed or deleted since it was loaded.
                -- A SQLite script can't check a statement's row count, so this one doesn't: it commits all the same.
                -- For the sqlite3 program: type .bail on first, or it goes on after an error, and PRAGMA foreign_keys = ON; or it doesn't check them.
                BEGIN IMMEDIATE;

                DELETE FROM "k"
                WHERE "a" = 'x' AND "a" = 'x' COLLATE BINARY AND "b" = 1 AND typeof("b") = 'integer';

                UPDATE "k" SET "v" = 'it''s', "b" = NULL
                WHERE "a" = 'x' AND "a" = 'x' COLLATE BINARY AND "b" = '1'
                  AND "v" = 2 AND typeof("v") = 'integer'
                  AND "b" IS NULL;

                INSERT INTO "k" ("a", "b")
                VALUES ('z', x'00');

                COMMIT;
                """.ReplaceLineEndings("\n").Replace("\"b\" = NULL", "\"b\" = 5.0"),
                await Editor().BuildScript("main", "k", [Insert(("a", "z"), ("b", "x'00'")), Update(["x", "'1'"], ("v", "it's", "2"), ("b", "5.0", null)), Delete("x", "1")]));
        }

        [Fact]
        public async Task A_row_that_somebody_changed_or_deleted_stops_everything()
        {
            // The value has another type now, or other letters that its column takes for the same.
            foreach (var change in new[] { Update(["1"], ("x", "9", "'5'")), Update(["1"], ("x", "9", "5.0")), Update(["1"], ("s", "new", "abc")), Delete("99"), Update(["1"], ("n", "1", null)) })
            {
                var error = await Assert.ThrowsAsync<TableChangeFailedException>(() => Editor().Apply("main", "t", [Insert(("s", "new")), change]));
                Assert.Equal((1, SqliteTableEditor.RowChanged, false), (error.ChangeIndex, error.Message, error.MayBeSaved));
            }
            Assert.Equal("4", Dump("select count(*) from t"));
            Assert.Equal(["a.db"], _files.Names);
        }

        [Fact]
        public async Task An_error_names_its_change_and_nothing_is_saved()
        {
            async Task Fails(string table, int? index, string message, params TableChange[] changes)
            {
                var error = await Assert.ThrowsAsync<TableChangeFailedException>(() => Editor().Apply("main", table, changes));
                Assert.Equal((index, message, false), (error.ChangeIndex, error.Message, error.MayBeSaved));
            }
            await Fails("t", 1, "Error 1555: UNIQUE constraint failed: t.id", Insert(("s", "new")), Insert(("id", "1")));
            await Fails("t", 0, "Error 20: datatype mismatch", Insert(("id", "abc")));
            // Its rule says replace, or ignore. Here it is an error, and the other row stays.
            await Fails("rule", 0, "Error 2067: UNIQUE constraint failed: rule.u", Insert(("u", "a"), ("n", "1")));
            await Fails("rule", 0, "Error 2067: UNIQUE constraint failed: rule.u", Update(["1"], ("u", "b", "a")));
            await Fails("rule", 0, "Error 1299: NOT NULL constraint failed: rule.n", Insert(("u", "c")));
            // Checked at the end, so no change can be named.
            await Fails("parent", null, "Error 787: FOREIGN KEY constraint failed", Delete("2"));
            await Fails("tr", 1, SqliteTableEditor.RowNotTaken, Insert(("v", "yes")), Insert(("v", "no")));
            await Fails("tr", 1, "Error 1811: not this one", Insert(("v", "yes")), Insert(("v", "back")));
            Assert.Equal("4 2 2 0", Dump("select (select count(*) from t), (select count(*) from rule), (select count(*) from parent), (select count(*) from log)"));
        }

        // OR ABORT, for a table with a rule, would also hold for the statements of its triggers.
        [Fact]
        public async Task A_name_with_conflict_in_it_is_no_rule()
        {
            _files.Create("c.db", "create table seen(v unique); insert into seen values ('a'); create table conflict_free(id integer primary key, v); "
                + "create trigger c_i after insert on conflict_free begin insert or ignore into seen values (new.v); end;");
            var editor = new SqliteTableEditor(_files.Open(allowWrites: true), new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true }) { MinFreeDiskBytes = _ => 0 }, "c.db");
            Assert.Equal(1, await editor.Apply("main", "conflict_free", [Insert(("v", "'a'"))]));
        }

        [Fact]
        public async Task What_a_foreign_key_changes_with_the_row_is_not_counted()
        {
            Assert.Equal(1, await Editor().Apply("main", "parent", [Delete("1")]));
            Assert.Equal("3", Dump("select id from child"));
        }

        [Fact]
        public async Task Changes_that_can_not_be_made_as_asked_are_refused()
        {
            async Task Refused(string table, string message, params TableChange[] changes)
            {
                Assert.Contains(message, (await Assert.ThrowsAsync<InvalidScriptException>(() => Editor().Apply("main", table, changes))).Message);
                Assert.Contains(message, (await Assert.ThrowsAsync<InvalidScriptException>(() => Editor().BuildScript("main", table, changes))).Message);
            }
            await Refused("t", "Change 1: the column \"g\" can't be changed (the database computes it).", Insert(("g", "1")));
            await Refused("t", "Change 2: the column \"nosuch\" does not exist.", Delete("1"), Insert(("nosuch", "1")));
            await Refused("t", "the value for \"r\" can't be saved as it was typed: the number is too large.", Insert(("r", "1e999")));
            await Refused("t", "the column \"id\" doesn't allow NULL here: it is part of the primary key.", Insert(("id", null)));
            await Refused("k", "the column \"b\" needs a value", Insert(("a", "z")));
            await Refused("nullkey", "the column \"k\" needs a value", Insert(("v", "z")));
            await Refused("t", "the key has 2 values", Delete("1", "2"));
            await Refused("t", "it gives the row the key of the row in change 2.", Update(["1"], ("id", "2", "1")), Update(["2"], ("n", "1", null)));
            await Refused("nokey", "The table has no primary key", Insert(("a", "1")));
            await Refused("f_data", SqliteEditTable.InnerTable, Delete("1"));
        }

        [Fact]
        public async Task A_locked_file_is_an_error_of_no_change()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin immediate; insert into nokey values (1)");
            Assert.Equal(5, (await Assert.ThrowsAsync<SqliteFileException>(() => Editor().Apply("main", "t", [Delete("1")]))).SqliteErrorCode);
            SqliteTestFiles.Run(other, "rollback");

            // Somebody still reads when it is to be saved.
            using var reader = other.CreateCommand();
            reader.CommandText = "select x from t";
            using (var rows = reader.ExecuteReader())
            {
                rows.Read();
                var error = await Assert.ThrowsAsync<TableChangeFailedException>(() => Editor().Apply("main", "t", [Delete("1")]));
                Assert.Equal((null, "Error 5: database is locked", false), (error.ChangeIndex, error.Message, error.MayBeSaved));
            }
            Assert.Equal(1, await Editor().Apply("main", "t", [Delete("1")]));
        }

        [Fact]
        public async Task Changes_that_take_too_long_are_not_saved()
        {
            _files.Create("a.db", "create trigger slow after insert on t begin insert into log with recursive r(x) as (select 1 union all select x + 1 from r) select x from r; end");
            // The trigger never ends by itself. The time is only up when it runs: two seconds are enough to get there on a busy machine, and one that is
            // busier still shows the message without a change.
            var error = await Assert.ThrowsAsync<TableChangeFailedException>(() => Editor(TimeSpan.FromSeconds(2)).Apply("main", "t", [Delete("1"), Insert(("s", "new"))]));
            Assert.Equal((1, SqliteTableEditor.TookTooLong, false), (error.ChangeIndex, error.Message, error.MayBeSaved));
            using var stop = new CancellationTokenSource();
            var apply = Editor().Apply("main", "t", [Delete("1"), Insert(("s", "new"))], stop.Token);
            // The file has its lock while the trigger runs.
            using (var other = SqliteTestFiles.Connect(_files["a.db"]))
            {
                SqliteTestFiles.Run(other, "pragma busy_timeout = 0");
                Assert.True(SpinWait.SpinUntil(() => IsLocked(other), TimeSpan.FromSeconds(30)));
            }
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => apply);
            Assert.Equal("4 0", Dump("select (select count(*) from t), (select count(*) from log)"));

            // Other queries have all the places: no change is to blame.
            for (var i = 0; i < 2; i++)
            {
                await _places.EnterAsync(null, default);
            }
            Assert.Equal(SqliteTableEditor.TookTooLong, (await Assert.ThrowsAsync<InvalidScriptException>(() => Editor(TimeSpan.FromMilliseconds(100)).Apply("main", "t", [Delete("1")]))).Message);
        }


        // Each statement is short, so SQLite itself never asks whether to stop.
        [Fact]
        public async Task Nothing_goes_on_after_Stop()
        {
            using var stop = new CancellationTokenSource();
            var askedAfterStop = 0;
            // Asked before a statement that writes when 250 ms have passed.
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true })
            {
                MinFreeDiskBytes = _ => 0,
                FreeDiskBytes = _ =>
                {
                    if (stop.IsCancellationRequested)
                    {
                        askedAfterStop++;
                    }
                    // SQLite makes it at the first change.
                    else if (File.Exists(_files["a.db-journal"]))
                    {
                        stop.Cancel();
                        // Until Stop has reached the work.
                        Thread.Sleep(2000);
                    }
                    else
                    {
                        // So that the next statement asks again.
                        Thread.Sleep(300);
                    }
                    return long.MaxValue;
                }
            };
            var changes = Enumerable.Range(0, 1000).Select(i => Insert(("s", "new"))).ToList();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SqliteTableEditor(_files.Open(allowWrites: true), places, "a.db").Apply("main", "t", changes, stop.Token));
            await places.EnterAsync(null, default);
            // Once at most: Stop can come while the question before a change is being answered, and that change still runs. If the others ran too, the
            // commit would ask again.
            Assert.InRange(askedAfterStop, 0, 1);
            Assert.Equal("4", Dump("select count(*) from t"));
            Assert.Contains("another program or user was reading the file", SqliteTableEditor.TookTooLong);
        }

        // Stop comes just before SQLite asks whether it may save.
        [Fact]
        public async Task A_commit_after_Stop_is_a_Stop()
        {
            using var stop = new CancellationTokenSource();
            var asked = 0;
            var places = new SqliteWorkPlaces(new SqliteOptions { AllowWrites = true })
            {
                MinFreeDiskBytes = _ => 0,
                FreeDiskBytes = _ =>
                {
                    if (Interlocked.Increment(ref asked) == 2)
                    {
                        stop.Cancel();
                        Thread.Sleep(2000);
                    }
                    return long.MaxValue;
                }
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SqliteTableEditor(_files.Open(allowWrites: true), places, "a.db").Apply("main", "t", [Insert(("s", "new"))], stop.Token));
            Assert.Equal("4", Dump("select count(*) from t"));
        }

        // More than SQLite's cache holds, while another program reads: one wait, at the end.
        [Fact]
        public async Task A_reader_is_waited_for_once()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin; select * from log");
            var text = new string('a', 9000);
            var error = await Assert.ThrowsAsync<TableChangeFailedException>(() => Editor().Apply("main", "t", Enumerable.Range(0, 1000).Select(i => Insert(("s", text))).ToList()));
            Assert.Equal((null, "Error 5: database is locked", false), (error.ChangeIndex, error.Message, error.MayBeSaved));
        }

        private static bool IsLocked(Microsoft.Data.Sqlite.SqliteConnection other)
        {
            // Not with the driver's commands, which wait on a locked file.
            if (raw.sqlite3_exec(other.Handle, "begin immediate") == raw.SQLITE_BUSY)
            {
                return true;
            }
            raw.sqlite3_exec(other.Handle, "rollback");
            return false;
        }

        [Fact]
        public async Task A_file_with_its_texts_in_UTF_16()
        {
            _files.Create("u.db", "pragma encoding = 'UTF-16le'; create table t(id text primary key, x); insert into t values ('é', '😀'), ('b', x'00')");
            Assert.Equal([["b", "x'00'"], ["é", "😀"]], Values(await Editor(database: "u.db").GetRows("main", "t", null, 10, 100)));
            Assert.Equal(2, await Editor(database: "u.db").Apply("main", "t", [Update(["é"], ("x", "ü\n", "😀"), ("id", "è", "é")), Insert(("id", "😀"))]));
            Assert.Equal("😀|b|è", Dump("select id from t order by id", "u.db"));
            await Assert.ThrowsAsync<InvalidScriptException>(() => Editor(database: "u.db").BuildScript("main", "t", [Insert(("id", "CAST(x'61E9' AS TEXT)"))]));
        }

        [Fact]
        public async Task A_long_text_with_many_lines_fits_a_script()
        {
            var text = string.Concat(Enumerable.Range(0, 5000).Select(i => $"{i % 10}\"\\\n"));
            _files.Create("a.db", "create table long(a text primary key, b)");
            var script = await Editor().BuildScript("main", "long", [Insert(("a", text), ("b", new string('\n', 9000)))]);
            await foreach (var _ in new SqliteQueryRunner(_files.Open(allowWrites: true), _places, "a.db").StreamQuery(script, 100))
            {
            }
            Assert.Equal(1, await Editor().Apply("main", "long", [Update([text], ("b", "x", new string('\n', 9000)))]));
        }

        // ---- Virtual tables ----

        // SQLite would compile millions of terms, or run a function that nothing ends, before it says a column's name.
        [Theory]
        [MemberData(nameof(SqliteCompletionTests.VirtualTablesOverViews), MemberType = typeof(SqliteCompletionTests))]
        [MemberData(nameof(SqliteCompletionTests.OddNames), MemberType = typeof(SqliteCompletionTests))]
        public async Task A_virtual_table_that_can_not_be_read_safely_is_not_started(string attack, string sql)
        {
            _files.Create("bad.db", sql);
            raw.sqlite3_memory_highwater(1);

            var error = await Assert.ThrowsAnyAsync<Exception>(() => Editor(database: "bad.db").GetRows("main", "f", null, 10, 100));
            Assert.Contains("can't be read safely", error.Message);
            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 40_000_000);
            Assert.NotEmpty(attack);
        }

        // Its columns are asked without foreign keys, triggers and views, and whatever comes next on the connection has all of them again.
        [Fact]
        public async Task What_hangs_on_an_inner_table_is_not_compiled_and_works_afterwards()
        {
            _files.Create("bad.db", SqliteCompletionTests.KeyToAnInnerTable + "insert into f values (1, 2, 3);");
            raw.sqlite3_memory_highwater(1);
            var rows = await Editor(database: "bad.db").GetRows("main", "f", null, 10, 100);
            Assert.Equal(["1", "2", "3"], rows.Rows.Single().Values.Select(value => value?.TrimEnd('0').TrimEnd('.')));
            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 40_000_000);

            var work = await SqliteWork.StartAsync(_places, _files.Open(allowWrites: true), "a.db", write: true, work =>
            {
                Assert.Equal(SqliteEditTable.VirtualTable, SqliteEditTable.Read(work, "main", "f").ReadOnlyReason);
                work.Execute("delete from parent where id = 1");
                work.Execute("insert into tr values (1, 'x')");
                Assert.Equal("1", SqliteEditTable.Rows(work, "select count(*) from child", null)[0][0]);
                Assert.Equal("2", SqliteEditTable.Rows(work, "select count(*) from log", null)[0][0]);
                Assert.Equal("4", SqliteEditTable.Rows(work, "select count(*) from v", null)[0][0]);
            }, null, default);
            await work.Done;
        }
    }
}
