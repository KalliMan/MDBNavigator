using MDBNavigator.Providers.Abstractions.Schema;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Text;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public sealed class SqliteDiagramTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();

        public void Dispose() => _files.Dispose();

        // The diagram of a file made with this SQL, read as the app reads it: with the locks of SqliteFileConnection.
        private async Task<DatabaseDiagram> Diagram(string sql)
        {
            _files.Create("a.db", sql);
            using var connection = _files.Open().Open("a.db");
            return await new SqliteSchemaReader(_files.Open(), connection).GetDiagram();
        }

        private static string[] Names(DatabaseDiagram diagram) => diagram.Tables.Select(table => table.Name).ToArray();

        // "name|type|flags": P for the primary key, N for one that takes null.
        private static string[] Columns(DatabaseDiagram diagram, string table)
            => diagram.Tables.Single(found => found.Name == table).Columns
                .Select(column => $"{column.Name}|{column.DataType}|{(column.IsPrimaryKey ? "P" : "")}{(column.IsNullable ? "N" : "")}").ToArray();

        private static string[] Keys(DatabaseDiagram diagram)
            => diagram.ForeignKeys.Select(key => $"{key.Name}: {key.FromTable}({string.Join(',', key.FromColumns)}) > {key.ToTable}({string.Join(',', key.ToColumns)})").ToArray();

        [Fact]
        public async Task Tables_come_in_the_trees_order_without_what_SQLite_made()
        {
            var diagram = await Diagram("""
                create table zeta (id integer primary key autoincrement);
                create table Alpha (x);
                create table search_history (x);
                create virtual table search using fts5(body);
                create virtual table old_search using fts4(body);
                create virtual table place using rtree(id, x1, x2);
                create view v as select x from Alpha;
                analyze;
                """);

            Assert.Equal(["Alpha", "search_history", "zeta"], Names(diagram));
            Assert.All(diagram.Tables, table => Assert.Equal("main", table.Schema));
            Assert.Empty(diagram.ForeignKeys);
            Assert.False(diagram.Truncated);
        }

        // SQLite's own answer for such a table is an error, "no such module", and it would end the whole read.
        [Fact]
        public async Task A_virtual_table_of_a_module_that_is_not_there_does_no_harm()
        {
            var diagram = await Diagram("""
                create table a (x);
                pragma writable_schema = on;
                insert into sqlite_schema (type, name, tbl_name, rootpage, sql)
                    values ('table', 'spatial', 'spatial', 0, 'CREATE VIRTUAL TABLE spatial USING VirtualSpatialIndex()');
                """);

            Assert.Equal(["a"], Names(diagram));
        }

        [Fact]
        public async Task Columns_have_their_type_the_primary_key_and_whether_they_take_null()
        {
            var diagram = await Diagram("""
                create table item (id integer primary key, code varchar(10) not null unique, note, twice as (id * 2), kept int as (id * 3) stored);
                create table by_text (code text primary key, n int);
                create table no_rowid (b int, a int, primary key (a, b)) without rowid;
                create table strict_one (code text primary key, x any) strict;
                create table bare (x int);
                """);

            // Unique is no primary key. As in the tree: a primary key that isn't the row's number takes null in SQLite, except in
            // STRICT and WITHOUT ROWID tables.
            Assert.Equal(["id|INTEGER|P", "code|varchar(10)|", "note||N", "twice||N", "kept|INT|N"], Columns(diagram, "item"));
            Assert.Equal(["code|TEXT|PN", "n|INT|N"], Columns(diagram, "by_text"));
            Assert.Equal(["b|INT|P", "a|INT|P"], Columns(diagram, "no_rowid"));
            Assert.Equal(["code|TEXT|P", "x|ANY|N"], Columns(diagram, "strict_one"));
            Assert.Equal(["x|INT|N"], Columns(diagram, "bare"));
        }

        [Fact]
        public async Task Keys_have_their_names_and_both_ends_spelled_as_the_tables_have_them()
        {
            var diagram = await Diagram("""
                create table Parent (Id integer primary key, Code text unique);
                create table pair (a int, b int, primary key (b, a)) without rowid;
                create table child (
                    id integer primary key,
                    p1 int references parent,
                    p2 int constraint named references PARENT (ID),
                    boss int references CHILD,
                    X int, y int, code text,
                    tripled as (x * 3) stored references Parent (id),
                    constraint "by code" foreign key (CODE) references parent (code) on delete cascade,
                    constraint fk_pair foreign key (x, y) references Pair,
                    constraint named foreign key (y, x) references pair (A, B),
                    foreign key (p1) references parent);
                """);

            // In the order of the text. A key without columns goes to the primary key's, in the primary key's order. Two keys may
            // have one name, and two without a name may say the same.
            Assert.Equal(
                [
                    ": child(p1) > Parent(Id)", "named: child(p2) > Parent(Id)", ": child(boss) > child(id)", ": child(tripled) > Parent(Id)",
                    "by code: child(code) > Parent(Code)", "fk_pair: child(X,y) > pair(b,a)", "named: child(y,X) > pair(a,b)", ": child(p1) > Parent(Id)"
                ],
                Keys(diagram));
            Assert.All(diagram.ForeignKeys, key => Assert.Equal(("main", "main"), (key.FromSchema, key.ToSchema)));
        }

        [Fact]
        public async Task Keys_that_lead_nowhere_are_left_out_and_the_others_keep_their_names()
        {
            var diagram = await Diagram("""
                create table parent (id integer primary key);
                create table bare (x int);
                create table pair (a int, b int, primary key (a, b));
                create view v as select 1 as a;
                create virtual table search using fts5(body);
                create table child (
                    a int constraint gone references missing (id),
                    b int constraint no_column references parent (nosuch),
                    c int constraint row_number references parent (rowid),
                    d int constraint no_primary_key references bare,
                    e int constraint one_of_two references pair,
                    f int constraint to_view references v (a),
                    g int constraint to_search references search (body),
                    h int constraint good references parent,
                    constraint two_of_one foreign key (a, b) references parent);
                """);

            Assert.Equal(["good: child(h) > parent(id)"], Keys(diagram));
        }

        [Fact]
        public async Task Names_that_differ_beyond_A_to_Z_are_two_tables()
        {
            var diagram = await Diagram("""
                create table É (id integer primary key);
                create table é (id integer primary key, up int references É, own int references é);
                create table "we'ird ""t"" 😀" (a integer primary key, "b,c" int references "WE'IRD ""T"" 😀");
                """);

            Assert.Equal(
                [": we'ird \"t\" 😀(b,c) > we'ird \"t\" 😀(a)", ": é(own) > é(id)", ": é(up) > É(id)"],
                Keys(diagram).Order(StringComparer.Ordinal));
        }

        // Both names are x and U+FFFD here. Such a table can't be asked for by its name, so it isn't drawn.
        [Fact]
        public async Task Names_that_are_not_UTF_8_do_no_harm()
        {
            _files.Create("a.db", "create table a (x);");
            CreateLatin1Tables("a.db", "x\u00E8", "x\u00E9");
            using var opened = _files.Open().Open("a.db");
            var reader = new SqliteSchemaReader(_files.Open(), opened);

            Assert.Equal(["a", "x\uFFFD", "x\uFFFD"], (await reader.GetTables()).Select(table => table.Name));
            Assert.Equal(["a"], Names(await reader.GetDiagram()));
        }

        // The unreadable table takes the place of the extra one that says there are more.
        [Fact]
        public async Task A_name_that_is_not_text_does_not_hide_that_tables_are_missing()
        {
            _files.Create("a.db", string.Concat(Enumerable.Range(1, SqliteDiagram.MaxTables + 10).Select(i => $"create table t{i:000} (x);")));
            CreateLatin1Tables("a.db", "a\u00E8");
            using var opened = _files.Open().Open("a.db");

            var diagram = await new SqliteSchemaReader(_files.Open(), opened).GetDiagram();

            Assert.Equal((SqliteDiagram.MaxTables, true), (diagram.Tables.Count, diagram.Truncated));
        }

        // As a program would that writes its names in Latin-1: they aren't valid UTF-8.
        private void CreateLatin1Tables(string file, params string[] names)
        {
            using (var connection = SqliteTestFiles.Connect(_files[file]))
            {
                foreach (var name in names)
                {
                    SqliteException.ThrowExceptionForRC(
                        raw.sqlite3_prepare_v2(connection.Handle, Encoding.Latin1.GetBytes($"create table \"{name}\" (y int references a);"), out var statement), connection.Handle);
                    using (statement)
                    {
                        Assert.Equal(raw.SQLITE_DONE, raw.sqlite3_step(statement));
                    }
                }
            }
        }

        // No file is known for which the two differ.
        [Fact]
        public void Keys_have_no_names_when_the_CREATE_text_has_another_number_of_them()
        {
            var (tables, _) = SqliteDiagram.Tables([new() { TableName = "t", Name = "id", IsPrimaryKey = true }]);
            SqliteDiagramKeyRow[] keys = [new() { TableName = "t", Id = 1, ColumnName = "id", ToTable = "t", ToColumn = "id" }, new() { TableName = "t", Id = 0, ColumnName = "id", ToTable = "t", ToColumn = "id" }];
            string[] NamesFor(string sql) => SqliteDiagram.ForeignKeys(tables, [new() { Name = "t", Sql = sql }], keys).Select(key => key.Name).ToArray();

            Assert.Equal(["", ""], NamesFor("CREATE TABLE t (id int constraint one references t)"));
            Assert.Equal(["one", "two"], NamesFor("CREATE TABLE t (id int constraint one references t constraint two references t)"));
        }

        // ALTER TABLE changes the CREATE text, and with it the order the names are found by.
        [Fact]
        public async Task Keys_keep_their_names_after_ALTER_TABLE()
        {
            var diagram = await Diagram("""
                create table parent (id integer primary key);
                create table child (a int constraint first references parent, b int constraint second references parent, c int, constraint third foreign key (c) references parent);
                alter table child add column d int constraint added references parent;
                alter table child drop column a;
                alter table child rename column b to b2;
                alter table parent rename to "new parent";
                """);

            Assert.Equal(["added: child(d) > new parent(id)", "second: child(b2) > new parent(id)", "third: child(c) > new parent(id)"], Keys(diagram).Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task Tables_beyond_the_limit_are_cut_with_their_keys()
        {
            string Tables(int count) => string.Concat(Enumerable.Range(1, count).Select(i => $"create table t{i:000} (id integer primary key, last int references t{count:000});"));

            var full = await Diagram(Tables(SqliteDiagram.MaxTables));
            File.Delete(_files["a.db"]);
            var cut = await Diagram(Tables(SqliteDiagram.MaxTables + 1));

            Assert.Equal((200, 200, false), (full.Tables.Count, full.ForeignKeys.Count, full.Truncated));
            Assert.Equal((200, 0, true), (cut.Tables.Count, cut.ForeignKeys.Count, cut.Truncated));
            Assert.Equal("t200", cut.Tables[^1].Name);
        }

        [Theory]
        [InlineData(0, 11, false)]
        [InlineData(1, 10, true)]
        public async Task A_table_that_does_not_fit_the_columns_is_left_out_whole(int more, int tables, bool truncated)
        {
            // Ten tables of 1,999 columns and one that fills the limit, or has one column too many.
            var last = SqliteDiagram.MaxColumnRows - 10 * 1999 + more;
            var diagram = await Diagram(string.Concat(Enumerable.Range(0, 11)
                .Select(i => $"create table t{i:00} ({string.Join(',', Enumerable.Range(0, i < 10 ? 1999 : last).Select(c => $"c{c}"))});")));

            Assert.Equal((tables, truncated), (diagram.Tables.Count, diagram.Truncated));
            Assert.All(diagram.Tables.Take(10), table => Assert.Equal(1999, table.Columns.Count));
        }

        // Reading a table's columns again for each key took 15 seconds here, and the read would end at its limit of 5.
        [Fact]
        public async Task Very_many_keys_to_a_wide_table_are_read_in_time()
        {
            string Columns(bool withKeys) => string.Join(',', Enumerable.Range(0, 1999).Select(c => $"c{c} int{(withKeys ? $" references t0 (c{c})" : "")}"));
            var diagram = await Diagram(string.Concat(Enumerable.Range(0, 10).Select(i => $"create table t{i} ({Columns(i > 0)});")));

            Assert.Equal((10, 9 * 1999, false), (diagram.Tables.Count, diagram.ForeignKeys.Count, diagram.Truncated));
        }

        [Fact]
        public async Task A_cancelled_read_ends()
        {
            _files.Create("a.db", "create table t (x);");
            using var connection = _files.Open().Open("a.db");

            await Assert.ThrowsAsync<OperationCanceledException>(() => new SqliteSchemaReader(_files.Open(), connection).GetDiagram(new CancellationToken(canceled: true)));
        }
    }
}
