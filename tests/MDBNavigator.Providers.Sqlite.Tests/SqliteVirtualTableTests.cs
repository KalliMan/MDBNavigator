using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // Which virtual tables may be asked for their columns, and that every place which would ask one looks first. SqliteCompletionTests has the
    // same files for autocomplete.
    public sealed class SqliteVirtualTableTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();

        public void Dispose() => _files.Dispose();

        private static readonly SqliteVirtualTable.Names Known = new(new HashSet<string> { "T", "PLACE_NODE", "V", "V 9", "BODY" }, new HashSet<string> { "V", "V 9", "BODY", "OTHER", "F_NODE", "F_CONFIG", "F_STAT" });

        [Theory]
        // Full-text search 5 has its columns in the text and reads only its own settings, so neither content= nor a view named like a column matters.
        [InlineData("CREATE VIRTUAL TABLE a USING fts5(x, y)", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts5(title, body, content='v')", true)]
        [InlineData("CREATE VIRTUAL TABLE \"a\" USING FTS5(body)", true)]
        [InlineData("CREATE VIRTUAL TABLE f USING fts5(x)", false)]
        [InlineData("CREATE VIRTUAL TABLE a USING rtree(id, x1, x2)", true)]
        [InlineData("CREATE VIRTUAL TABLE place USING rtree(id, x1, x2)", true)]
        [InlineData("CREATE VIRTUAL TABLE f USING rtree(id, x1, x2)", false)]
        [InlineData("CREATE VIRTUAL TABLE f USING geopoly(a)", false)]
        // Full-text search 3 and 4 can take the columns from the content's table. A view is an error for SQLite then (SwitchOff). OTHER is a virtual table.
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(x, body, tokenize=porter)", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content=\"\", x)", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content=, x)", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(x, CONTENT=[T])", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content='t')", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(x, content='v')", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content=v 9)", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content=\"v 9\")", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content =other)", false)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content=other)", false)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content=missing)", false)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content= t)", false)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content=/*c*/t)", false)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4(content='t', content='other')", false)]
        [InlineData("CREATE VIRTUAL TABLE f USING fts4(x)", false)]
        // Always the same columns.
        [InlineData("CREATE VIRTUAL TABLE a USING fts5vocab(v, row)", true)]
        [InlineData("CREATE VIRTUAL TABLE a USING fts4aux(v)", true)]
        // A module nobody knows, and a text that SQLite doesn't write.
        [InlineData("CREATE VIRTUAL TABLE a USING anything('t')", false)]
        [InlineData("CREATE VIRTUAL TABLE b USING fts5(x)", false)]
        [InlineData("CREATE VIRTUAL TABLE IF NOT EXISTS a USING fts5(x)", false)]
        [InlineData("CREATE VIEW a AS select 1", false)]
        public void Only_a_table_whose_module_starts_with_little_is_worth_asking(string sql, bool isWorthAsking)
        {
            var name = new[] { "f", "place" }.FirstOrDefault(name => sql.Contains($" {name} ")) ?? "a";
            Assert.Equal(isWorthAsking, SqliteVirtualTable.IsWorthAsking(name, sql, Known));
        }

        [Fact]
        public void The_statistics_belong_to_an_R_tree_too()
        {
            var names = new SqliteVirtualTable.Names(new HashSet<string>(), new HashSet<string> { "SQLITE_STAT1" });

            Assert.False(SqliteVirtualTable.IsWorthAsking("a", "CREATE VIRTUAL TABLE a USING rtree(id, x1, x2)", names));
            Assert.True(SqliteVirtualTable.IsWorthAsking("a", "CREATE VIRTUAL TABLE a USING fts5(x)", names));
        }

        // 0xFFFD: not valid UTF-8. SQLite ends the text at 0, and takes 0xFEFF for a blank.
        [Theory]
        [InlineData(0xFFFD)]
        [InlineData(0)]
        [InlineData(0xFEFF)]
        public void A_character_that_SQLite_reads_in_another_way_or_a_very_long_text_is_not_asked(int character)
        {
            Assert.False(SqliteVirtualTable.IsWorthAsking("a", $"CREATE VIRTUAL TABLE a USING fts5(x{(char)character})", Known));
            Assert.False(SqliteVirtualTable.IsWorthAsking("a", $"CREATE VIRTUAL TABLE a USING fts5({new string('x', SqliteVirtualTable.MaxText)})", Known));
        }

        // 110 seconds, when each = looked at the rest of the text.
        [Theory]
        [InlineData("fts5", "c=")]
        [InlineData("fts4", "content=")]
        [InlineData("fts4", "content='',")]
        [InlineData("fts4", "((")]
        public void Many_options_take_no_time(string module, string text)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();

            SqliteVirtualTable.IsWorthAsking("a", $"CREATE VIRTUAL TABLE a USING {module}({string.Concat(Enumerable.Repeat(text, 99_000 / text.Length))}c)", Known);

            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 1);
        }

        // SQLite tells which tables it keeps for itself only when it prepares a DROP. The app goes by the names.
        [Fact]
        public void The_tables_SQLite_keeps_for_itself_are_those_it_refuses_to_drop()
        {
            _files.Create("a.db", """
                create virtual table f3 using fts3(a); create virtual table F4 using fts4(a); create virtual table f5 using "fts5"(a); create virtual table r using rtree(id, x1, x2);
                create virtual table i using rtree_i32(id, x1, x2); create virtual table g using geopoly(a); create table plain (id integer primary key autoincrement);
                create table f4_data (x); create table f5_segments (x); create table r_idx (x); create table plain_content (x); create table _node (x);
                insert into plain values (1); analyze;
                """);
            using var connection = _files.Open().Open("a.db");
            var scripts = new SqliteScriptGenerator(connection);
            using var others = SqliteTestFiles.Connect(_files["a.db"]);
            raw.sqlite3_db_config(others.Handle!, raw.SQLITE_DBCONFIG_DEFENSIVE, 1, out _);
            var tables = SqliteTestFiles.Run(connection, "select group_concat(name) from sqlite_schema where type = 'table'")!.ToString()!.Split(',');

            Assert.Equal(36, tables.Length);
            foreach (var table in tables)
            {
                var refused = raw.sqlite3_prepare_v2(others.Handle!, $"drop table \"{table}\"", out var statement) == raw.SQLITE_ERROR ? raw.sqlite3_errmsg(others.Handle!).utf8_to_string() : null;
                statement.Dispose();
                Assert.Equal((table, refused is null ? $"DROP TABLE \"{table}\";" : $"-- SQLite refuses this: {refused}.\n-- DROP TABLE \"{table}\";\n"), (table, scripts.GetDropTableScript("main", table)));
            }
        }

        // The rule the whole provider goes by. After an update of SQLite that writes another text, all ordinary tables would count as virtual.
        [Fact]
        public void SQLite_begins_the_text_of_every_ordinary_table_the_same_way()
        {
            _files.Create("a.db", """
                create  /* c */ table
                  if not exists main.a (id integer primary key autoincrement, x);
                CREATE	TABLE"b"(x); insert into a values (1, 2);
                create table c as select * from a;
                create table d (x primary key) without rowid;
                create table e (x int) strict;
                alter table b rename to "b 2"; alter table c add column y; alter table c drop column x;
                create virtual table f using fts5(x); create virtual table g using fts4(x); create virtual table h using rtree(id, x1, x2);
                create virtual table if not exists main.i using fts5(x);
                analyze;
                """);
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);

            const string text = "select group_concat(name, ' ' order by name) from sqlite_schema where type = 'table' and ";
            Assert.Equal("f g h i", SqliteTestFiles.Run(connection, $"{text} not {SqliteVirtualTable.IsOrdinarySql}"));
            Assert.Equal("f g h i", SqliteTestFiles.Run(connection, $"{text} substr(sql, 1, 13) <> 'CREATE TABLE '"));
        }

        private readonly SqliteWorkPlaces _places = new(new SqliteOptions { MaxConcurrentQueries = 1 });

        private SqliteWorkReads Work(TimeSpan? time = null) => new(_places, _files.Open(), "a.db") { Time = time ?? TimeSpan.FromSeconds(30) };

        private async Task WorkIsOver()
        {
            await _places.EnterAsync(null, default);
            _places.Leave();
        }

        [Theory]
        [MemberData(nameof(SqliteCompletionTests.VirtualTablesOverViews), MemberType = typeof(SqliteCompletionTests))]
        public async Task The_tree_the_diagram_and_the_scripts_do_not_ask_such_a_table(string attack, string sql)
        {
            _files.Create("a.db", sql);
            using var connection = _files.Open().Open("a.db");
            var reader = new SqliteSchemaReader(_files.Open(), connection, Work());
            var scripts = new SqliteScriptGenerator(connection, Work());
            raw.sqlite3_memory_highwater(1);

            Assert.Equal(SqliteVirtualTable.Refusal, (await Assert.ThrowsAsync<SqliteFileException>(() => reader.GetTableDefinition("main", "f"))).Message);
            Assert.Equal(["c0"], (await reader.GetTableDefinition("main", "t")).Columns.Select(column => column.ColumnName));
            Assert.Equal(["t"], (await reader.GetDiagram()).Tables.Select(table => table.Name));
            Assert.Equal(SqliteVirtualTable.Refusal, (await Assert.ThrowsAsync<SqliteFileException>(() => scripts.GetInsertTableScript("main", "f"))).Message);
            Assert.Contains("fts4 fts5 rtree".Split(' '), module => scripts.GetCreateTableScript("main", "f").Result.Contains(module));
            Assert.Equal("DROP TABLE \"f\";", scripts.GetDropTableScript("main", "f"));
            Assert.Equal("DROP TABLE \"t\";", scripts.GetDropTableScript("main", "t"));

            Assert.True(raw.sqlite3_memory_highwater(0) < 20_000_000, $"{attack}: {raw.sqlite3_memory_highwater(0)} bytes");
        }

        // Names that SQLite and the app read in two ways: what looks like the table f is the virtual one. So nothing is asked, not even t.
        [Theory]
        [MemberData(nameof(SqliteCompletionTests.OddNames), MemberType = typeof(SqliteCompletionTests))]
        public async Task Nothing_is_asked_in_a_file_with_names_that_can_not_be_told_apart(string attack, string sql)
        {
            _files.Create("a.db", sql);
            using var connection = _files.Open().Open("a.db");
            var reader = new SqliteSchemaReader(_files.Open(), connection, Work());
            var scripts = new SqliteScriptGenerator(connection, Work());
            raw.sqlite3_memory_highwater(1);

            foreach (var table in new[] { "f", "t" })
            {
                Assert.Equal(SqliteVirtualTable.NameRefusal, (await Assert.ThrowsAsync<SqliteFileException>(() => reader.GetTableDefinition("main", table))).Message);
                Assert.Equal(SqliteVirtualTable.NameRefusal, (await Assert.ThrowsAsync<SqliteFileException>(() => scripts.GetInsertTableScript("main", table))).Message);
                Assert.EndsWith($"\nDROP TABLE \"{table}\";", scripts.GetDropTableScript("main", table));
            }
            var diagram = await reader.GetDiagram();
            Assert.Empty(diagram.Tables);
            Assert.True(diagram.Truncated);

            Assert.True(raw.sqlite3_memory_highwater(0) < 20_000_000, $"{attack}: {raw.sqlite3_memory_highwater(0)} bytes");
        }

        // Asking for the table's name as it is read here would ask the view.
        [Fact]
        public async Task A_table_whose_name_is_not_UTF_8_is_not_asked()
        {
            _files.Create("a.db", SqliteCompletionTests.OneNameForTwo);
            using var connection = _files.Open().Open("a.db");
            var reader = new SqliteSchemaReader(_files.Open(), connection, Work());
            raw.sqlite3_memory_highwater(1);

            Assert.Equal(["t"], (await reader.GetDiagram()).Tables.Select(table => table.Name));
            Assert.Empty((await reader.GetTableDefinition("main", $"n{(char)0xFFFD}")).Columns);
            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 20_000_000);
        }

        // An ordinary use: the texts are in a table, the search names a view with them.
        [Fact]
        public async Task An_ordinary_virtual_table_has_its_columns()
        {
            _files.Create("a.db", SqliteCompletionTests.Posts);
            using var connection = _files.Open().Open("a.db");
            var reader = new SqliteSchemaReader(_files.Open(), connection, Work());
            var scripts = new SqliteScriptGenerator(connection, Work());

            var search = await reader.GetTableDefinition("main", "search");
            Assert.Equal(["title||True", "body||True"], search.Columns.Select(column => $"{column.ColumnName}|{column.DataType}|{column.IsNullable}"));
            Assert.Empty(search.Indexes!);
            Assert.Empty(search.Constraints!);
            Assert.Equal(["id", "title", "body"], (await reader.GetTableDefinition("main", "old")).Columns.Select(column => column.ColumnName));
            Assert.Equal(["id|INT|True", "x1|REAL|True", "x2|REAL|True"],
                (await reader.GetTableDefinition("main", "place")).Columns.Select(column => $"{column.ColumnName}|{column.DataType}|{column.IsNullable}"));
            Assert.Equal("INSERT INTO \"search\" (\"title\", \"body\")\nVALUES (NULL, NULL);", await scripts.GetInsertTableScript("main", "search"));
            await WorkIsOver();
        }

        // The columns stand in the text, so the view isn't needed for them.
        [Fact]
        public async Task A_full_text_table_over_a_view_has_its_own_columns()
        {
            _files.Create("a.db", SqliteCompletionTests.OverViews);
            using var connection = _files.Open().Open("a.db");
            var reader = new SqliteSchemaReader(_files.Open(), connection, Work());

            Assert.Equal(["body"], (await reader.GetTableDefinition("main", "search")).Columns.Select(column => column.ColumnName));
            Assert.Equal("INSERT INTO \"search\" (\"body\")\nVALUES (NULL);", await new SqliteScriptGenerator(connection, Work()).GetInsertTableScript("main", "search"));
            // Without columns of its own: SQLite isn't allowed to look into the view.
            Assert.Equal(SqliteVirtualTable.Refusal, (await Assert.ThrowsAsync<SqliteFileException>(() => reader.GetTableDefinition("main", "bare"))).Message);
            // Another virtual table would be started too.
            Assert.Equal(SqliteVirtualTable.Refusal, (await Assert.ThrowsAsync<SqliteFileException>(() => reader.GetTableDefinition("main", "chain"))).Message);
        }

        // An R-tree prepares a DELETE of its inner table when it starts, and SQLite compiles the keys, triggers and views behind it.
        [Fact]
        public async Task What_hangs_on_an_inner_table_is_not_compiled()
        {
            _files.Create("a.db", SqliteCompletionTests.KeyToAnInnerTable);
            using var connection = _files.Open().Open("a.db");
            raw.sqlite3_memory_highwater(1);

            Assert.Equal(["id", "x1", "x2"], (await new SqliteSchemaReader(_files.Open(), connection, Work()).GetTableDefinition("main", "f")).Columns.Select(column => column.ColumnName));
            Assert.StartsWith("INSERT INTO \"f\"", await new SqliteScriptGenerator(connection, Work()).GetInsertTableScript("main", "f"));
            await WorkIsOver();

            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 20_000_000);
        }

        // Another connection than the one that asked: keys, triggers and views work there.
        [Fact]
        public async Task A_users_statement_has_its_keys_triggers_and_views()
        {
            _files.Create("a.db", SqliteCompletionTests.Posts);
            using (var connection = _files.Open().Open("a.db"))
            {
                await new SqliteSchemaReader(_files.Open(), connection, Work()).GetTableDefinition("main", "old");
                await new SqliteSchemaReader(_files.Open(), connection, Work()).GetCompletionSchema();
            }

            var usual = await Work().RunAsync(work => Switches(work.Database), default);
            var off = await Work().RunAsync(work =>
            {
                SqliteVirtualTable.SwitchOff(work.Database);
                return Switches(work.Database);
            }, default);
            Assert.Equal([1, 1, 1], usual);
            Assert.Equal([0, 0, 0], off);

            // Foreign keys, triggers, views (SQLITE_DBCONFIG_ENABLE_VIEW). -1: only asks.
            static int[] Switches(sqlite3 database) => new[] { raw.SQLITE_DBCONFIG_ENABLE_FKEY, raw.SQLITE_DBCONFIG_ENABLE_TRIGGER, 1015 }.Select(option =>
            {
                Assert.Equal(raw.SQLITE_OK, raw.sqlite3_db_config(database, option, -1, out var isOn));
                return isOn;
            }).ToArray();
        }

        // The request never waits without an end: neither for a place nor for SQLite.
        [Fact]
        public async Task Without_a_place_or_time_a_virtual_table_has_an_error_and_an_ordinary_one_its_columns()
        {
            _files.Create("a.db", SqliteCompletionTests.Posts);
            using var connection = _files.Open().Open("a.db");
            var reader = new SqliteSchemaReader(_files.Open(), connection, Work(TimeSpan.FromMilliseconds(200)));
            var scripts = new SqliteScriptGenerator(connection, Work(TimeSpan.FromMilliseconds(200)));

            await _places.EnterAsync(null, default);
            Assert.Equal(SqliteWorkReads.NoPlace, (await Assert.ThrowsAsync<SqliteFileException>(() => reader.GetTableDefinition("main", "search"))).Message);
            Assert.Equal(SqliteWorkReads.NoPlace, (await Assert.ThrowsAsync<SqliteFileException>(() => scripts.GetInsertTableScript("main", "search"))).Message);
            Assert.Equal(3, (await reader.GetTableDefinition("main", "posts")).Columns.Count());
            Assert.Equal("DROP TABLE \"search\";", scripts.GetDropTableScript("main", "search"));
            _places.Leave();

            // SQLite in one long call: the request goes on, the thread keeps the place until it is over.
            using var isOver = new ManualResetEventSlim();
            Assert.Equal(SqliteWorkReads.TooSlow, (await Assert.ThrowsAsync<SqliteFileException>(
                () => Work(TimeSpan.FromMilliseconds(200)).RunAsync(_ => { isOver.Wait(); return 1; }, default))).Message);
            Assert.False(_places.TryEnter());
            isOver.Set();
            await WorkIsOver();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.GetTableDefinition("main", "search", new CancellationToken(true)));
            using var abandoned = new CancellationTokenSource(100);
            await _places.EnterAsync(null, default);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Work().RunAsync(_ => 1, abandoned.Token));
            _places.Leave();
        }

        // The content is an ordinary table, so SQLite is asked, and ends at its limits.
        [Fact]
        public async Task Content_that_needs_too_much_is_said()
        {
            _files.Create("a.db", $"create table t (x); create virtual table f using fts4(content=\"t\"); {SqliteCompletionTests.DoublingColumns("t", "x", 24)}");
            using var connection = _files.Open().Open("a.db");
            raw.sqlite3_memory_highwater(1);

            Assert.Equal(SqliteWorkReads.TooLarge, (await Assert.ThrowsAsync<SqliteFileException>(() => new SqliteSchemaReader(_files.Open(), connection, Work()).GetTableDefinition("main", "f"))).Message);
            await WorkIsOver();
            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 100_000_000);
        }

        // SQLite would hold the name once for each column and each key: gigabytes.
        [Fact]
        public async Task A_very_long_table_name_costs_little_in_the_diagram_the_tree_and_the_scripts()
        {
            var name = new string('n', 1_000_000);
            _files.Create("a.db", $"create table p (id integer primary key); {SqliteCompletionTests.LongName}"
                // One column with 3,000 keys, of which each would have both names again.
                + $"create table {name[1..]} (up{string.Concat(Enumerable.Repeat(" references p on delete cascade on update cascade", 3_000))});");
            using var connection = _files.Open().Open("a.db");
            var reader = new SqliteSchemaReader(_files.Open(), connection);
            var scripts = new SqliteScriptGenerator(connection);
            raw.sqlite3_memory_highwater(1);

            var diagram = await reader.GetDiagram();
            Assert.Equal([1, 1, 1, 1_990], diagram.Tables.Select(table => table.Columns.Count).Order());
            Assert.True(diagram.Truncated);
            Assert.InRange(diagram.ForeignKeys.Count, 1, 10);
            Assert.Equal(1_990, (await reader.GetTableDefinition("main", name)).Columns.Count());
            Assert.StartsWith("-- This also deletes rows in: \"nnn", scripts.GetDropTableScript("main", "p"));

            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 100_000_000);
        }

        // The app reads the catalog with functions that SQLite looks up like tables. Such a table was started in the function's place, on the request's
        // thread: 8 to 10 seconds and 965 MB for each of these answers.
        [Theory]
        [InlineData("pragma_table_xinfo")]
        [InlineData("pragma_index_list")]
        [InlineData("PRAGMA_FOREIGN_KEY_LIST")]
        [InlineData("pragma_module_list")]
        [InlineData("json_each")]
        public async Task A_virtual_table_named_like_a_function_of_the_catalog_is_not_started(string name)
        {
            const string tables = "create table p (id integer primary key); create table c (a text, up references p on delete cascade, primary key (a));";
            _files.Create("plain.db", tables);
            _files.Create("a.db", $"""
                {tables} {SqliteCompletionTests.Doubling(22)} create virtual table "{name}" using fts4(content="v22", x);
                pragma writable_schema = on; update sqlite_schema set sql = 'CREATE VIRTUAL TABLE "{name}" USING fts4(content="v22")' where name = '{name}';
                """);
            var expected = await AnswersAsync("plain.db");
            raw.sqlite3_memory_highwater(1);

            Assert.Equal(expected, await AnswersAsync("a.db"));
            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 40_000_000);
        }

        private async Task<string> AnswersAsync(string database)
        {
            using var connection = _files.Open().Open(database);
            var reader = new SqliteSchemaReader(_files.Open(), connection);
            var scripts = new SqliteScriptGenerator(connection);
            var diagram = await reader.GetDiagram();
            return System.Text.Json.JsonSerializer.Serialize(new object?[]
            {
                diagram.Tables.Where(table => table.Name is "p" or "c"), diagram.ForeignKeys, await reader.GetTableDefinition("main", "c"),
                scripts.GetDropTableScript("main", "p"), await scripts.GetInsertTableScript("main", "c"), await scripts.GetCreateTableScript("main", "c")
            });
        }

        // A column's name that each of its keys repeats, and a table's that each column of one key does.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_very_long_name_in_many_keys_costs_little(bool isOneKey)
        {
            var columns = string.Join(", ", Enumerable.Range(0, 1_900).Select(i => $"c{i}"));
            _files.Create("a.db", isOneKey
                ? $"create table t ({columns}, foreign key ({columns}) references {new string('n', 1_000_000)});"
                : $"create table t ({new string('c', 1_000_000)} int{string.Concat(Enumerable.Repeat(" references t", 2_000))});");
            using var connection = _files.Open().Open("a.db");
            var reader = new SqliteSchemaReader(_files.Open(), connection);
            raw.sqlite3_memory_highwater(1);
            var before = GC.GetTotalAllocatedBytes();

            // The PRAGMA would take 1 MB for each key, and nothing would stop it. So the keys are left out, and the answers say so.
            var diagram = await reader.GetDiagram();
            Assert.Empty(diagram.ForeignKeys);
            Assert.True(diagram.Truncated);
            Assert.StartsWith("-- More tables can be affected: ", new SqliteScriptGenerator(connection).GetDropTableScript("main", "t"));
            Assert.Equal(["FOREIGN KEY"], (await reader.GetTableDefinition("main", "t")).Constraints!.Select(constraint => constraint.ConstraintType));

            Assert.InRange(raw.sqlite3_memory_highwater(0), 1, 100_000_000);
            Assert.InRange(GC.GetTotalAllocatedBytes() - before, 1, 500_000_000);
        }
    }
}
